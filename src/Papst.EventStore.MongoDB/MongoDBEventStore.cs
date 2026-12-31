using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using Papst.EventStore.Documents;
using Papst.EventStore.Exceptions;

namespace Papst.EventStore.MongoDB;

public class MongoDBEventStore : IEventStore, System.IDisposable
{
  private readonly IMongoDatabase _database;
  private readonly IMongoCollection<EventStreamDocument> _documentsCollection;
  private readonly IMongoCollection<MongoEventStreamMetadata> _metadataCollection;
  private readonly TimeProvider _timeProvider;
  private readonly IEventTypeProvider _eventTypeProvider;
  private readonly MongoDBEventStoreOptions _options;
  private readonly ILogger<MongoDBEventStore> _logger;
  private readonly ILoggerFactory _loggerFactory;
  private readonly System.Threading.SemaphoreSlim _indexCreationLock = new(1, 1);
  private bool _indexesCreated = false;
  private static readonly object _conventionLock = new();
  private static bool _conventionsRegistered = false;

  public MongoDBEventStore(
    ILogger<MongoDBEventStore> logger,
    ILoggerFactory loggerFactory,
    IOptions<MongoDBEventStoreOptions> options,
    TimeProvider timeProvider,
    IEventTypeProvider eventTypeProvider)
  {
    _logger = logger;
    _loggerFactory = loggerFactory;
    _options = options.Value;
    _timeProvider = timeProvider;
    _eventTypeProvider = eventTypeProvider;

    // Register BSON conventions for GUID serialization as strings
    RegisterConventions();

    var client = new MongoClient(_options.ConnectionString);
    _database = client.GetDatabase(_options.DatabaseName);
    _documentsCollection = _database.GetCollection<EventStreamDocument>(_options.CollectionName);
    _metadataCollection = _database.GetCollection<MongoEventStreamMetadata>(_options.StreamMetadataCollectionName);
  }

  internal static void RegisterConventions()
  {
    lock (_conventionLock)
    {
      if (_conventionsRegistered) return;

      // Register convention to serialize GUIDs as strings
      var guidSerializer = new GuidSerializer(BsonType.String);
      BsonSerializer.RegisterSerializer(guidSerializer);

      // Register custom serializer for JObject
      BsonSerializer.RegisterSerializer(typeof(Newtonsoft.Json.Linq.JObject), new JObjectBsonSerializer());

      _conventionsRegistered = true;
    }
  }

  private async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
  {
    if (_indexesCreated) return;

    await _indexCreationLock.WaitAsync(cancellationToken);
    try
    {
      if (_indexesCreated) return;

      _logger.EnsuringIndexes();

      // Index on StreamId and Version for efficient querying
      var documentsIndexKeysDefinition = Builders<EventStreamDocument>.IndexKeys
        .Ascending(d => d.StreamId)
        .Ascending(d => d.Version);
      var documentsIndexModel = new CreateIndexModel<EventStreamDocument>(documentsIndexKeysDefinition);
      await _documentsCollection.Indexes.CreateOneAsync(documentsIndexModel, cancellationToken: cancellationToken);

      // Index on Name for future use (event name queries)
      var nameIndexKeysDefinition = Builders<EventStreamDocument>.IndexKeys
        .Ascending(d => d.Name);
      var nameIndexModel = new CreateIndexModel<EventStreamDocument>(nameIndexKeysDefinition);
      await _documentsCollection.Indexes.CreateOneAsync(nameIndexModel, cancellationToken: cancellationToken);

      // Index for reading over multiple streams in chronological order
      await _documentsCollection.Indexes.CreateOneAsync(
        new CreateIndexModel<EventStreamDocument>(MongoDBCrossStreamQuery.ChronologicalIndex),
        cancellationToken: cancellationToken);

      // The metadata does not need an index, StreamId is its _id

      _logger.IndexesCreated();
      _indexesCreated = true;
    }
    finally
    {
      _indexCreationLock.Release();
    }
  }

  public async Task<IEventStream> GetAsync(Guid streamId, CancellationToken cancellationToken = default)
  {
    _logger.GetEventStream(streamId);
    
    var filter = Builders<MongoEventStreamMetadata>.Filter.Eq(m => m.StreamId, streamId);
    var metadata = await _metadataCollection.Find(filter).FirstOrDefaultAsync(cancellationToken);

    if (metadata == null)
    {
      throw new EventStreamNotFoundException(streamId, "Stream not found in MongoDB");
    }

    return new MongoDBEventStream(
      metadata.StreamId,
      metadata.Version,
      metadata.NextVersion,
      metadata.Created,
      metadata.MetaData,
      metadata.TargetTypeName,
      _timeProvider,
      _eventTypeProvider,
      _documentsCollection,
      _metadataCollection,
      _loggerFactory.CreateLogger<MongoDBEventStream>()
    );
  }

  public async Task<ILowLevelEventStream> GetLowLevelAsync(Guid streamId, CancellationToken cancellationToken = default)
  {
    _logger.GetEventStream(streamId);
    
    var filter = Builders<MongoEventStreamMetadata>.Filter.Eq(m => m.StreamId, streamId);
    var metadata = await _metadataCollection.Find(filter).FirstOrDefaultAsync(cancellationToken);

    if (metadata == null)
    {
      throw new EventStreamNotFoundException(streamId, "Stream not found in MongoDB");
    }

    return new MongoDBEventStream(
      metadata.StreamId,
      metadata.Version,
      metadata.NextVersion,
      metadata.Created,
      metadata.MetaData,
      metadata.TargetTypeName,
      _timeProvider,
      _eventTypeProvider,
      _documentsCollection,
      _metadataCollection,
      _loggerFactory.CreateLogger<MongoDBEventStream>()
    );
  }

  public Task<IEventStream> CreateAsync(
    Guid streamId,
    string targetTypeName,
    CancellationToken cancellationToken = default) =>
    CreateAsync(streamId, targetTypeName, null, null, null, null, null, cancellationToken);

  public async Task<IEventStream> CreateAsync(
    Guid streamId,
    string targetTypeName,
    string? tenantId,
    string? userId,
    string? username,
    string? comment,
    System.Collections.Generic.Dictionary<string, string>? additionalMetaData,
    CancellationToken cancellationToken = default)
  {
    _logger.CreatingEventStream(streamId, targetTypeName);
    
    var metadata = new MongoEventStreamMetadata
    {
      StreamId = streamId,
      Version = 0,
      NextVersion = 0,
      Created = _timeProvider.GetLocalNow(),
      TargetTypeName = targetTypeName,
      MetaData = new EventStreamMetaData
      {
        TenantId = tenantId,
        UserId = userId,
        UserName = username,
        Comment = comment,
        Additional = additionalMetaData
      },
      LatestSnapshotVersion = null
    };

    try
    {
      await _metadataCollection.InsertOneAsync(metadata, new InsertOneOptions(), cancellationToken);
    }
    catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
    {
      throw new EventStreamAlreadyExistsException(streamId, "Stream already exists in MongoDB");
    }

    return new MongoDBEventStream(
      metadata.StreamId,
      metadata.Version,
      metadata.NextVersion,
      metadata.Created,
      metadata.MetaData,
      metadata.TargetTypeName,
      _timeProvider,
      _eventTypeProvider,
      _documentsCollection,
      _metadataCollection,
      _loggerFactory.CreateLogger<MongoDBEventStream>()
    );
  }

  public async Task DeleteAsync(Guid streamId, CancellationToken cancellationToken = default)
  {
    _logger.DeletingEventStream(streamId);

    var metadataFilter = Builders<MongoEventStreamMetadata>.Filter.Eq(m => m.StreamId, streamId);
    var metadata = await _metadataCollection.Find(metadataFilter).FirstOrDefaultAsync(cancellationToken);

    if (metadata == null)
    {
      throw new EventStreamNotFoundException(streamId, "Stream not found in MongoDB");
    }

    var documentsFilter = Builders<EventStreamDocument>.Filter.Eq(d => d.StreamId, streamId);

    // Try to delete documents and metadata atomically using a transaction (replica set).
    // Fall back to sequential deletes on a standalone MongoDB that does not support transactions.
    var client = _documentsCollection.Database.Client;
    long deletedDocuments;
    try
    {
      using var session = await client.StartSessionAsync(cancellationToken: cancellationToken);
      session.StartTransaction();

      try
      {
        var documentsResult = await _documentsCollection.DeleteManyAsync(session, documentsFilter, cancellationToken: cancellationToken);
        await _metadataCollection.DeleteOneAsync(session, metadataFilter, cancellationToken: cancellationToken);

        await session.CommitTransactionAsync(cancellationToken);
        deletedDocuments = documentsResult.DeletedCount;
      }
      catch (Exception ex)
      {
        if (session.IsInTransaction)
        {
          await session.AbortTransactionAsync(cancellationToken);
        }
        _logger.TransactionException(ex, streamId);
        throw;
      }
    }
    catch (System.NotSupportedException)
    {
      // MongoDB standalone doesn't support transactions, fall back to non-transactional deletes
      _logger.TransactionNotSupported(streamId);

      var documentsResult = await _documentsCollection.DeleteManyAsync(documentsFilter, cancellationToken);
      await _metadataCollection.DeleteOneAsync(metadataFilter, cancellationToken);
      deletedDocuments = documentsResult.DeletedCount;
    }

    _logger.DeletedEventStream(streamId, deletedDocuments);
  }

  public async Task<EventStorePage> ReadAsync(EventStoreQuery query, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(query);
    query.Validate();
    if (query.MatchesNothing)
    {
      return EventStorePage.Create([], query);
    }

    await EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);

    IReadOnlyCollection<Guid>? streamIds = await FindStreamsAsync(query, cancellationToken).ConfigureAwait(false);
    IFindFluent<EventStreamDocument, EventStreamDocument> find = _documentsCollection
      .Find(MongoDBCrossStreamQuery.Page(streamIds, query))
      .Sort(MongoDBCrossStreamQuery.Sort(query.Descending));
    if (query.Count < int.MaxValue)
    {
      find = find.Limit(query.Count + 1);
    }

    return EventStorePage.Create(await find.ToListAsync(cancellationToken).ConfigureAwait(false), query);
  }

  public async Task<long> CountAsync(EventStoreFilter filter, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(filter);
    if (filter.MatchesNothing)
    {
      return 0;
    }

    await EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);

    IReadOnlyCollection<Guid>? streamIds = await FindStreamsAsync(filter, cancellationToken).ConfigureAwait(false);
    return await _documentsCollection
      .CountDocumentsAsync(MongoDBCrossStreamQuery.Filter(streamIds, filter), cancellationToken: cancellationToken)
      .ConfigureAwait(false);
  }

  /// <summary>
  /// The ids of the streams to read, null for all streams
  /// </summary>
  private async Task<IReadOnlyCollection<Guid>?> FindStreamsAsync(EventStoreFilter filter, CancellationToken cancellationToken)
    => filter.StreamFilter is null
      ? filter.StreamIds
      : await _metadataCollection
        .Find(MongoDBCrossStreamQuery.Streams(filter))
        .Project(stream => stream.StreamId)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);

  public void Dispose()
  {
    _indexCreationLock?.Dispose();
  }
}
