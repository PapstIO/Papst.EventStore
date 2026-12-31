using Microsoft.Extensions.Logging;
using Papst.EventStore.Documents;
using Papst.EventStore.Exceptions;
using Papst.EventStore.FileSystem.Entities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Papst.EventStore.FileSystem;
internal sealed class FileSystemEventStream : IEventStream, ILowLevelEventStream
{
  private const string FileNameFormat = "000000000000";

  private static readonly JsonSerializerOptions _jsonOptions = new()
  {
    Converters = { new JObjectJsonConverter() }
  };

  private readonly ILogger<FileSystemEventStream> _logger;
  private readonly string _path;
  private FileSystemStreamIndexEntity _entity;
  private readonly IEventTypeProvider _eventTypeProvider;

  public Guid StreamId => _entity.StreamId;

  public ulong Version => _entity.Version;

  public DateTimeOffset Created => _entity.Created;
  
  public ulong? LatestSnapshotVersion => _entity.LatestSnapshotVersion;

  public EventStreamMetaData MetaData => _entity.MetaData;

  public FileSystemEventStream(ILogger<FileSystemEventStream> logger, string path, FileSystemStreamIndexEntity entity, IEventTypeProvider eventTypeProvider)
  {
    _logger = logger;
    _path = path;
    _entity = entity;
    _eventTypeProvider = eventTypeProvider;
  }

  /// <inheritdoc/>
  public async Task AppendAsync<TEvent>(Guid id, TEvent evt, EventStreamMetaData? metaData = null, CancellationToken cancellationToken = default) where TEvent : notnull
  {
    string eventName = _eventTypeProvider.ResolveType(typeof(TEvent));
    EventStreamDocument document = EventStreamDocument.Create(
      StreamId,
      id,
      _entity.NextVersion,
      eventName,
      evt,
      eventName,
      _entity.TargetType,
      metaData);

    await AppendInternalAsync(document, cancellationToken).ConfigureAwait(false);
    await UpdateIndexAsync().ConfigureAwait(false);
  }

  public async Task AppendAsync(Guid id, string eventType, JObject evt, EventStreamMetaData? metaData = null, CancellationToken cancellationToken = default)
  {
    EventStreamDocument document = new()
    {
      StreamId = StreamId,
      Version = _entity.NextVersion,
      Time = DateTimeOffset.Now,
      DataType = eventType,
      Data = evt,
      DocumentType = EventStreamDocumentType.Event,
      MetaData = metaData ?? new EventStreamMetaData(),
      TargetType = _entity.TargetType,
      Id = id,
      Name = eventType
    };

    await AppendInternalAsync(document, cancellationToken).ConfigureAwait(false);
    await UpdateIndexAsync().ConfigureAwait(false);
  }

  public async Task AppendSnapshotAsync<TEntity>(
    Guid id,
    TEntity entity,
    EventStreamMetaData? metaData = null,
    CancellationToken cancellationToken = default
  ) where TEntity : notnull
  {
    string eventName = typeof(TEntity).Name;
    EventStreamDocument document = EventStreamDocument.Create(
      StreamId,
      id,
      _entity.NextVersion,
      eventName,
      entity,
      eventName,
      _entity.TargetType,
      metaData,
      EventStreamDocumentType.Snapshot);

    await AppendInternalAsync(document, cancellationToken).ConfigureAwait(false);
    _entity = _entity with
    {
      LatestSnapshotVersion = document.Version
    };
    await UpdateIndexAsync().ConfigureAwait(false);
  }

  /// <inheritdoc/>
  public Task<IEventStoreTransactionAppender> CreateTransactionalBatchAsync()
  {
    return Task.FromResult<IEventStoreTransactionAppender>(new FileSystemEventStoreTransaction(this));
  }
  
  private class FileSystemEventStoreTransaction(FileSystemEventStream stream) : IEventStoreTransactionAppender
  {
    private readonly List<EventStreamDocumentTemplate> _events = [];
    public IEventStoreTransactionAppender Add<TEvent>(
      Guid id,
      TEvent evt,
      EventStreamMetaData? metaData = null,
      CancellationToken cancellationToken = default
    ) where TEvent : notnull
    {
      string eventName = stream._eventTypeProvider.ResolveType(typeof(TEvent));
      _events.Add(new(
        id,
        JObject.FromObject(evt),
        eventName,
        eventName,
        metaData ?? new(),
        stream._entity.TargetType
      ));

      return this;
    }

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
      if (_events.Count == 0)
      {
        return;
      }
      
      FileSystemStreamIndexEntity previous = stream._entity;
      List<ulong> written = [];
      try
      {
        foreach (EventStreamDocumentTemplate evt in _events)
        {
          EventStreamDocument document = EventStreamDocument.Create(
            stream.StreamId,
            evt.DocumentId,
            stream._entity.NextVersion,
            evt.Name,
            evt.Data,
            evt.DataType,
            evt.TargetType,
            evt.MetaData);

          await stream.WriteDocumentAsync(document, cancellationToken).ConfigureAwait(false);
          written.Add(document.Version);
        }

        await stream.UpdateIndexAsync().ConfigureAwait(false);
      }
      catch
      {
        // the index still ends before the batch, remaining files would block the versions for later events
        stream._entity = previous;
        foreach (ulong version in written)
        {
          File.Delete(stream.GetDocumentPath(version));
        }

        throw;
      }
    }

    private record EventStreamDocumentTemplate(
      Guid DocumentId,
      JObject Data,
      string DataType,
      string Name,
      EventStreamMetaData MetaData,
      string TargetType
    );
  }

  /// <inheritdoc/>
  public async Task<EventStreamDocument?> GetLatestSnapshot(CancellationToken cancellationToken = default)
  {
    if (!_entity.LatestSnapshotVersion.HasValue)
    {
      return null;
    }

    string fileName = GetDocumentPath(_entity.LatestSnapshotVersion.Value);
    if (!File.Exists(fileName))
    {
      throw new EventStreamVersionNotFoundException(StreamId, _entity.LatestSnapshotVersion.Value, "The Version File does not exist!");
    }

    await using var stream = File.OpenRead(fileName);
    EventStreamDocument? entity = await JsonSerializer.DeserializeAsync<EventStreamDocument>(stream, _jsonOptions, cancellationToken: cancellationToken).ConfigureAwait(false);
    if (entity is null)
    {
      throw new EventStreamVersionNotFoundException(StreamId, _entity.LatestSnapshotVersion.Value, "The Version is not readable!");
    }

    return entity;
  }

  /// <inheritdoc/>
  public IAsyncEnumerable<EventStreamDocument> ListAsync(ulong startVersion= 0u, CancellationToken cancellationToken = default)
    => ListAsync(startVersion, _entity.Version, cancellationToken);

  /// <inheritdoc/>
  public async IAsyncEnumerable<EventStreamDocument> ListAsync(ulong startVersion, ulong endVersion, [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    Logging.ReadingEventStream(_logger, StreamId, startVersion, endVersion);
    ulong currentVersion = startVersion;
    while (!cancellationToken.IsCancellationRequested && currentVersion <= endVersion)
    {
      string versionPath = Path.Combine(_path, VersionToPath(currentVersion));
      string fileName = $"{currentVersion.ToString(FileNameFormat)}.json";
      if (!File.Exists(Path.Combine(versionPath, fileName)))
      {
        throw new EventStreamVersionNotFoundException(StreamId, currentVersion, "The Version File does not exist!");
      }
      Logging.ReadingEvent(_logger, StreamId, currentVersion);
      await using FileStream stream = File.OpenRead(Path.Combine(versionPath, fileName));
      EventStreamDocument? entity = await JsonSerializer.
        DeserializeAsync<EventStreamDocument>(stream, _jsonOptions, cancellationToken: cancellationToken)
        .ConfigureAwait(false);
      if (entity == null)
      {
        throw new EventStreamVersionNotFoundException(StreamId, currentVersion, "The Version is not readable!");
      }
      yield return entity;
      currentVersion++;
    }
  }

  public async IAsyncEnumerable<EventStreamDocument> ListDescendingAsync(ulong endVersion, ulong startVersion,
    [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    Logging.ReadingEventStream(_logger, StreamId, startVersion, endVersion);
    ulong currentVersion = endVersion;
    while (!cancellationToken.IsCancellationRequested && currentVersion >= startVersion && currentVersion <= endVersion)
    {
      string versionPath = Path.Combine(_path, VersionToPath(currentVersion));
      string fileName = $"{currentVersion.ToString(FileNameFormat)}.json";
      if (!File.Exists(Path.Combine(versionPath, fileName)))
      {
        throw new EventStreamVersionNotFoundException(StreamId, currentVersion, "The Version File does not exist!");
      }
      Logging.ReadingEvent(_logger, StreamId, currentVersion);
      await using FileStream stream = File.OpenRead(Path.Combine(versionPath, fileName));
      EventStreamDocument? entity = await JsonSerializer.
        DeserializeAsync<EventStreamDocument>(stream, _jsonOptions, cancellationToken: cancellationToken)
        .ConfigureAwait(false);
      if (entity == null)
      {
        throw new EventStreamVersionNotFoundException(StreamId, currentVersion, "The Version is not readable!");
      }
      yield return entity;
      currentVersion--;
    }
  }

  public IAsyncEnumerable<EventStreamDocument> ListDescendingAsync(ulong endVersion, CancellationToken cancellationToken = default)
    => ListDescendingAsync(endVersion, 0u, cancellationToken);

  public async Task UpdateStreamMetaData(EventStreamMetaData metaData, CancellationToken cancellationToken = default)
  {
    _entity = _entity with
    {
      MetaData = metaData
    };
    await UpdateIndexAsync().ConfigureAwait(false);
  }


  private async Task AppendInternalAsync(EventStreamDocument document, CancellationToken cancellationToken = default)
  {
    await WriteDocumentAsync(document, cancellationToken).ConfigureAwait(false);
    await UpdateIndexAsync().ConfigureAwait(false);
  }

  /// <summary>
  /// Writes the document and advances the stream, without writing the index
  /// </summary>
  private async Task WriteDocumentAsync(EventStreamDocument document, CancellationToken cancellationToken)
  {
    string fileName = GetDocumentPath(document.Version);
    Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
    if (File.Exists(fileName))
    {
      throw new EventStreamVersionMismatchException(document.StreamId, "Version already exists!");
    }

    Logging.AppendingEvent(_logger, document.DataType, document.StreamId, document.Version);
    byte[] content = JsonSerializer.SerializeToUtf8Bytes(document, _jsonOptions);
    // CreateNew fails if another writer has created the file in the meantime, so only an own file is deleted below
    FileStream file = new(fileName, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    try
    {
      await using (file.ConfigureAwait(false))
      {
        await file.WriteAsync(content, cancellationToken).ConfigureAwait(false);
      }
    }
    catch
    {
      // do not leave an incomplete file behind
      File.Delete(fileName);
      throw;
    }

    _entity = _entity with
    {
      Updated = document.Time,
      Version = document.Version,
      NextVersion = document.Version + 1,
    };
  }

  private string GetDocumentPath(ulong version)
    => Path.Combine(_path, VersionToPath(version), $"{version.ToString(FileNameFormat)}.json");

  private static string VersionToPath(ulong version) => (version / 100).ToString("0000000000");

  private async Task UpdateIndexAsync()
    => await File.WriteAllTextAsync(
      Path.Combine(_path, FileSystemEventStore.IndexFileName),
      JsonSerializer.Serialize(_entity)).ConfigureAwait(false);
}
