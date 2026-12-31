using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Papst.EventStore.Documents;
using Papst.EventStore.EntityFrameworkCore.Database;

namespace Papst.EventStore.EntityFrameworkCore;
internal sealed class EntityFrameworkEventStream : IEventStream, ILowLevelEventStream
{
  private readonly ILogger<EntityFrameworkEventStream> _logger;
  private readonly EventStoreDbContext _dbContext;
  private readonly EventStreamEntity _stream;
  private readonly IEventTypeProvider _eventTypeProvider;

  public EntityFrameworkEventStream(
    ILogger<EntityFrameworkEventStream> logger,
    EventStoreDbContext dbContext,
    EventStreamEntity stream,
    IEventTypeProvider eventTypeProvider
  )
  {
    _logger = logger;
    _dbContext = dbContext;
    _stream = stream;
    _eventTypeProvider = eventTypeProvider;
    MetaData = StreamMetaDataMapper.Map(stream);
  }

  public Guid StreamId => _stream.StreamId;

  public ulong Version => _stream.Version;

  public DateTimeOffset Created => _stream.Created;
  
  public ulong? LatestSnapshotVersion => _stream.LatestSnapshotVersion;
  
  /// <inheritdoc />
  public EventStreamMetaData MetaData { get; private set; }

  public async Task AppendAsync<TEvent>(
    Guid id,
    TEvent evt,
    EventStreamMetaData? metaData = null,
    CancellationToken cancellationToken = default
  ) where TEvent : notnull
  {
    string eventName = _eventTypeProvider.ResolveType(typeof(TEvent));
    EventStreamDocumentEntity document = CreateEventEntity(id, evt, metaData, eventName);
    _stream.Version = _stream.NextVersion;
    _stream.NextVersion++;
    _stream.Updated = DateTimeOffset.Now;
    
    Logging.AppendingEvent(_logger, document.DataType, document.StreamId, document.Version);
    _dbContext.Streams.Attach(_stream);
    await _dbContext.Documents.AddAsync(document, cancellationToken).ConfigureAwait(false);
    await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
  }

  public async Task AppendAsync(
    Guid id,
    string eventType,
    JObject evt,
    EventStreamMetaData? metaData = null,
    CancellationToken cancellationToken = default
  )
  {
    EventStreamDocumentEntity document = new()
    {
      Id = id,
      StreamId = StreamId,
      Type = EventStreamDocumentEntityType.Event,
      Version = _stream.NextVersion,
      Time = DateTimeOffset.Now,
      Name = eventType,
      DataType = eventType,
      TargetType = _stream.TargetType,
      Data = evt.ToString(Newtonsoft.Json.Formatting.None),
      MetaData = new()
      {
        UserId = metaData?.UserId,
        UserName = metaData?.UserName,
        TenantId = metaData?.TenantId,
        Comment = metaData?.Comment,
        Additional = metaData?.Additional
      }
    };

    _stream.Version = _stream.NextVersion;
    _stream.NextVersion++;
    _stream.Updated = DateTimeOffset.Now;

    Logging.AppendingEvent(_logger, document.DataType, document.StreamId, document.Version);
    _dbContext.Streams.Attach(_stream);
    await _dbContext.Documents.AddAsync(document, cancellationToken).ConfigureAwait(false);
    await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
  }
  
  public async Task AppendSnapshotAsync<TEntity>(
    Guid id,
    TEntity entity,
    EventStreamMetaData? metaData = null,
    CancellationToken cancellationToken = default
  ) where TEntity : notnull
  {
    string eventName = typeof(TEntity).Name;
    EventStreamDocumentEntity document = CreateEventEntity(id, entity, metaData, eventName, EventStreamDocumentEntityType.Snapshot);
    _stream.Version = _stream.NextVersion;
    _stream.NextVersion++;
    _stream.Updated = DateTimeOffset.Now;
    _stream.LatestSnapshotVersion = _stream.Version;
    
    Logging.AppendingEvent(_logger, document.DataType, document.StreamId, document.Version);
    _dbContext.Streams.Attach(_stream);
    await _dbContext.Documents.AddAsync(document, cancellationToken).ConfigureAwait(false);
    await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
  }


  public Task<IEventStoreTransactionAppender> CreateTransactionalBatchAsync()
    => Task.FromResult<IEventStoreTransactionAppender>(new EntityFrameworkCoreTransactionalBatchAppender(this, _dbContext));
  

  public async Task<EventStreamDocument?> GetLatestSnapshot(CancellationToken cancellationToken = default)
  {
    if (!_stream.LatestSnapshotVersion.HasValue)
    {
      return null;
    }

    EventStreamDocumentEntity? document = await _dbContext.Documents
      .FirstOrDefaultAsync(
        doc => doc.StreamId == StreamId && doc.Version == _stream.LatestSnapshotVersion.Value,
        cancellationToken
      ).ConfigureAwait(false);

    if (document is null)
    {
      return null;
    }

    return Map(document);
  }

  public IAsyncEnumerable<EventStreamDocument> ListAsync(ulong startVersion = 0u, CancellationToken cancellationToken = default) 
    => ListAsync(startVersion, _stream.Version, cancellationToken);

  public IAsyncEnumerable<EventStreamDocument> ListAsync(ulong startVersion, ulong endVersion, CancellationToken cancellationToken = default) =>
    _dbContext.Documents
      .Where(doc => 
        doc.StreamId == StreamId 
        && doc.Version >= startVersion 
        && doc.Version <= endVersion)
      .OrderBy(doc => doc.Version)
      .AsNoTracking()
      .AsAsyncEnumerable()
      .Select(Map);

  public IAsyncEnumerable<EventStreamDocument> ListDescendingAsync(ulong endVersion, ulong startVersion,
    CancellationToken cancellationToken = default)
    => _dbContext.Documents
      .Where(doc => 
        doc.StreamId == StreamId 
        && doc.Version <= endVersion
        && doc.Version >= startVersion)
      .OrderByDescending(doc => doc.Version)
      .AsNoTracking()
      .AsAsyncEnumerable()
      .Select(Map);

  public IAsyncEnumerable<EventStreamDocument> ListDescendingAsync(ulong endVersion, CancellationToken cancellationToken = default)
  => ListDescendingAsync(endVersion, 0u, cancellationToken);

  public async Task UpdateStreamMetaData(EventStreamMetaData metaData, CancellationToken cancellationToken = default)
  {
    _dbContext.Streams.Attach(_stream);
    _stream.MetaDataUserId = metaData.UserId;
    _stream.MetaDataTenantId = metaData.TenantId;
    _stream.MetaDataUserName = metaData.UserName;
    _stream.MetaDataComment = metaData.Comment;
    _stream.MetaDataAdditionJson = StreamMetaDataMapper.SerializeAdditional(metaData.Additional);
    await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    MetaData = metaData;
  }

  /// <remarks>
  /// Do not translate this to SQL: SQL Server returns NULL when the additional meta data is selected from the JSON column
  /// </remarks>
  internal static EventStreamDocument Map(EventStreamDocumentEntity doc) => new()
  {
    Id = doc.Id,
    StreamId = doc.StreamId,
    DocumentType = doc.Type == EventStreamDocumentEntityType.Event ? EventStreamDocumentType.Event : EventStreamDocumentType.Snapshot,
    Version = doc.Version,
    Time = doc.Time,
    Name = doc.Name,
    Data = JObject.Parse(doc.Data),
    DataType = doc.DataType,
    TargetType = doc.TargetType,
    MetaData = new()
    {
      UserId = doc.MetaData.UserId,
      UserName = doc.MetaData.UserName,
      TenantId = doc.MetaData.TenantId,
      Comment = doc.MetaData.Comment,
      Additional = doc.MetaData.Additional,
    },
  };

  private EventStreamDocumentEntity CreateEventEntity<TEvent>(Guid id, TEvent evt, EventStreamMetaData? metaData, string eventName, EventStreamDocumentEntityType documentType = EventStreamDocumentEntityType.Event)
    where TEvent : notnull
    => CreateEventEntity(id, JsonSerializer.Serialize(evt), metaData, eventName, documentType, _stream.NextVersion);

  private EventStreamDocumentEntity CreateEventEntity(
    Guid id,
    string data,
    EventStreamMetaData? metaData,
    string eventName,
    EventStreamDocumentEntityType documentType,
    ulong version
  )
  {
    EventStreamDocumentEntity document = new()
    {
      Id = id,
      StreamId = StreamId,
      Type = documentType,
      Version = version,
      Time = DateTimeOffset.Now,
      Name = eventName,
      DataType = eventName,
      TargetType = _stream.TargetType,
      Data = data,
      MetaData = new()
      {
        UserId = metaData?.UserId,
        UserName = metaData?.UserName,
        TenantId = metaData?.TenantId,
        Comment = metaData?.Comment,
        Additional = metaData?.Additional
      }
    };
    
    return document;
  }

  private class EntityFrameworkCoreTransactionalBatchAppender(EntityFrameworkEventStream stream, EventStoreDbContext context) 
    : IEventStoreTransactionAppender
  {
    private readonly List<(Guid Id, string Data, EventStreamMetaData? MetaData, string EventName)> _items = [];

    public IEventStoreTransactionAppender Add<TEvent>(
      Guid id,
      TEvent evt,
      EventStreamMetaData? metaData = null,
      CancellationToken cancellationToken = default
    ) where TEvent: notnull
    {
      _items.Add((id, JsonSerializer.Serialize(evt), metaData, stream._eventTypeProvider.ResolveType(evt.GetType())));

      return this;
    }

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
      if (_items.Count == 0)
      {
        return;
      }
      
      // the versions are assigned here, because the stream can advance between adding and committing
      ulong nextVersion = stream._stream.NextVersion;
      foreach ((Guid id, string data, EventStreamMetaData? metaData, string eventName) in _items)
      {
        EventStreamDocumentEntity entity = stream.CreateEventEntity(
          id, data, metaData, eventName, EventStreamDocumentEntityType.Event, nextVersion++);
        Logging.AppendingEvent(stream._logger, entity.DataType, entity.StreamId, entity.Version);
        await context.Documents.AddAsync(entity, cancellationToken).ConfigureAwait(false);
      }
      
      stream._stream.Version = nextVersion - 1;
      stream._stream.NextVersion = nextVersion;
      stream._stream.Updated = DateTimeOffset.Now;
      context.Streams.Attach(stream._stream);
      
      await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
  }
}
