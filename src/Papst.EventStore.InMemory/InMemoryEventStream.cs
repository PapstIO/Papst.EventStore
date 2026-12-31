using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Papst.EventStore.Documents;

namespace Papst.EventStore.InMemory;

internal class InMemoryEventStream : IEventStream, ILowLevelEventStream
{
  // Guards _events: appends can race stream reads when the store is shared
  // across threads (e.g. an application host processing events on background
  // threads while tests seed streams).
  private readonly Lock _lock = new();
  private readonly List<EventStreamDocument> _events = new();
  private readonly ulong _initialVersion;
  private readonly TimeProvider _tp;
  private readonly string _targetType;
  private readonly IEventTypeProvider _typeProvider;

  public InMemoryEventStream(
    Guid streamId,
    ulong version,
    DateTimeOffset created,
    EventStreamMetaData metaData,
    TimeProvider tp,
    string targetType,
    IEventTypeProvider typeProvider)
  {
    StreamId = streamId;
    _initialVersion = version;
    Created = created;
    MetaData = metaData;
    _tp = tp;
    _targetType = targetType;
    _typeProvider = typeProvider;
  }

  public Guid StreamId { get; }

  public ulong Version
  {
    get
    {
      lock (_lock)
      {
        return VersionUnlocked;
      }
    }
  }

  private ulong VersionUnlocked => _events.Count == 0 ? _initialVersion : _events.Max(e => e.Version);

  // Version to assign to the next appended event. An empty stream starts at 0 so the
  // first event is version 0, matching the persisted stores (Cosmos, EF Core, FileSystem)
  // and making this in-memory store a faithful test double for them.
  private ulong NextVersionUnlocked => _events.Count == 0 ? _initialVersion : _events.Max(e => e.Version) + 1;

  public DateTimeOffset Created { get; }

  public ulong? LatestSnapshotVersion
  {
    get
    {
      lock (_lock)
      {
        return _events
          .Where(e => e.DocumentType == EventStreamDocumentType.Snapshot)
          .MaxBy(e => e.Version)?
          .Version;
      }
    }
  }

  public EventStreamMetaData MetaData { get; private set; }

  public Task<EventStreamDocument?> GetLatestSnapshot(CancellationToken cancellationToken = default)
  {
    lock (_lock)
    {
      return Task.FromResult(_events.LastOrDefault(e => e.DocumentType == EventStreamDocumentType.Snapshot));
    }
  }

  public Task AppendAsync<TEvent>(Guid id, TEvent evt, EventStreamMetaData? metaData = null,
    CancellationToken cancellationToken = default) where TEvent : notnull
  {
    string name = _typeProvider.ResolveType(typeof(TEvent));
    lock (_lock)
    {
      _events.Add(new EventStreamDocument()
      {
        StreamId = StreamId,
        Version = NextVersionUnlocked,
        Time = _tp.GetLocalNow(),
        DataType = name,
        Data = JObject.FromObject(evt),
        DocumentType = EventStreamDocumentType.Event,
        MetaData = metaData ?? new EventStreamMetaData(),
        TargetType = _targetType,
        Id = id,
        Name = name
      });
    }

    return Task.CompletedTask;
  }

  public Task AppendAsync(Guid id, string eventType, JObject evt, EventStreamMetaData? metaData = null,
    CancellationToken cancellationToken = default)
  {
    lock (_lock)
    {
      _events.Add(new EventStreamDocument()
      {
        StreamId = StreamId,
        Version = NextVersionUnlocked,
        Time = _tp.GetLocalNow(),
        DataType = eventType,
        Data = evt,
        DocumentType = EventStreamDocumentType.Event,
        MetaData = metaData ?? new EventStreamMetaData(),
        TargetType = _targetType,
        Id = id,
        Name = eventType
      });
    }

    return Task.CompletedTask;
  }

  public Task AppendSnapshotAsync<TEntity>(Guid id, TEntity entity, EventStreamMetaData? metaData = null,
    CancellationToken cancellationToken = default) where TEntity : notnull
  {
    lock (_lock)
    {
      _events.Add(new EventStreamDocument()
      {
        StreamId = StreamId,
        Version = NextVersionUnlocked,
        Time = _tp.GetLocalNow(),
        DataType = _targetType,
        Data = JObject.FromObject(entity),
        DocumentType = EventStreamDocumentType.Snapshot,
        MetaData = metaData ?? new EventStreamMetaData(),
        TargetType = _targetType,
        Id = id,
        Name = _targetType
      });
    }

    return Task.CompletedTask;
  }

  public Task<IEventStoreTransactionAppender> CreateTransactionalBatchAsync()
  {
    return Task.FromResult<IEventStoreTransactionAppender>(
      new InMemoryTransactionalBatch(_lock, _events, _typeProvider, _tp, StreamId, _targetType));
  }

  public IAsyncEnumerable<EventStreamDocument> ListAsync(ulong startVersion = 0,
    CancellationToken cancellationToken = default)
  {
    lock (_lock)
    {
      return _events.Where(evt => evt.Version >= startVersion).ToList().ToAsyncEnumerable();
    }
  }

  public IAsyncEnumerable<EventStreamDocument> ListAsync(ulong startVersion, ulong endVersion,
    CancellationToken cancellationToken = default)
  {
    lock (_lock)
    {
      return _events
        .Where(evt => evt.Version >= startVersion && evt.Version <= endVersion)
        .ToList()
        .ToAsyncEnumerable();
    }
  }

  public IAsyncEnumerable<EventStreamDocument> ListDescendingAsync(ulong endVersion, ulong startVersion,
    CancellationToken cancellationToken = default)
  {
    lock (_lock)
    {
      return _events.Where(evt => evt.Version >= startVersion && evt.Version <= endVersion)
        .OrderByDescending(evt => evt.Version)
        .ToList()
        .ToAsyncEnumerable();
    }
  }

  public IAsyncEnumerable<EventStreamDocument> ListDescendingAsync(ulong endVersion,
    CancellationToken cancellationToken = default)
  {
    lock (_lock)
    {
      return _events.Where(evt => evt.Version <= endVersion)
        .OrderByDescending(evt => evt.Version)
        .ToList()
        .ToAsyncEnumerable();
    }
  }

  public Task UpdateStreamMetaData(EventStreamMetaData metaData, CancellationToken cancellationToken = default)
  {
    MetaData = metaData;
    return Task.CompletedTask;
  }

  /// <summary>
  /// A copy of the events of the stream, without snapshots
  /// </summary>
  internal IReadOnlyList<EventStreamDocument> GetEvents()
  {
    lock (_lock)
    {
      return _events.Where(evt => evt.DocumentType == EventStreamDocumentType.Event).ToList();
    }
  }
}

internal class InMemoryTransactionalBatch(
  Lock syncRoot,
  List<EventStreamDocument> events,
  IEventTypeProvider typeProvider,
  TimeProvider tp,
  Guid streamId,
  string targetType) : IEventStoreTransactionAppender
{
  private readonly List<Action> _actions = [];

  public IEventStoreTransactionAppender Add<TEvent>(Guid id, TEvent evt, EventStreamMetaData? metaData = null,
    CancellationToken cancellationToken = default) where TEvent : notnull
  {
    string name = typeProvider.ResolveType(typeof(TEvent));
    _actions.Add(() => events.Add(new EventStreamDocument()
    {
      StreamId = streamId,
      Version = events.Count == 0 ? 0UL : events.Max(e => e.Version) + 1,
      Time = tp.GetLocalNow(),
      DataType = name,
      Data = JObject.FromObject(evt),
      DocumentType = EventStreamDocumentType.Event,
      MetaData = metaData ?? new EventStreamMetaData(),
      TargetType = targetType,
      Id = id,
      Name = name
    }));

    return this;
  }

  public Task CommitAsync(CancellationToken cancellationToken = default)
  {
    lock (syncRoot)
    {
      foreach (var action in _actions)
      {
        action();
      }
    }

    return Task.CompletedTask;
  }
}
