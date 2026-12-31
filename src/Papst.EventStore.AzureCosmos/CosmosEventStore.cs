using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Papst.EventStore.AzureCosmos.Database;
using Papst.EventStore.Documents;
using Papst.EventStore.Exceptions;
using System.Net;

namespace Papst.EventStore.AzureCosmos;

internal sealed class CosmosEventStore(
  ILogger<CosmosEventStore> logger,
  ILoggerFactory loggerFactory,
  IOptions<CosmosEventStoreOptions> options,
  CosmosDatabaseProvider dbProvider,
  IEventTypeProvider eventTypeProvider,
  ICosmosIdStrategy idStrategy,
  TimeProvider timeProvider
)
  : IEventStore
{
  internal const string IndexDocumentName = "Index";

  public async Task<IEventStream> GetAsync(Guid streamId, CancellationToken cancellationToken = default)
  {
    logger.GetEventStream(streamId);
    ItemResponse<EventStreamIndexEntity>? stream;
    try
    {
      stream = await dbProvider.Container
        .ReadItemAsync<EventStreamIndexEntity>(
          IndexDocumentName,
          new(streamId.ToString()),
          cancellationToken: cancellationToken).ConfigureAwait(false);
    }
    catch (CosmosException e) when (e.StatusCode == HttpStatusCode.NotFound)
    {
      if (options.Value.BuildIndexOnNotFound)
      {
        stream = await ReadStreamAndBuildIndex(streamId, cancellationToken).ConfigureAwait(false);
      }
      else
      {
        throw new EventStreamNotFoundException(streamId, "Event Stream has not been found!", e);
      }
    }

    return new CosmosEventStream(
      loggerFactory.CreateLogger<CosmosEventStream>(),
      options.Value,
      stream.Resource,
      dbProvider,
      eventTypeProvider,
      idStrategy,
      timeProvider);
  }

  public async Task<ILowLevelEventStream> GetLowLevelAsync(Guid streamId, CancellationToken cancellationToken = default)
  {
    logger.GetEventStream(streamId);
    ItemResponse<EventStreamIndexEntity>? stream;
    try
    {
      stream = await dbProvider.Container
        .ReadItemAsync<EventStreamIndexEntity>(
          IndexDocumentName,
          new(streamId.ToString()),
          cancellationToken: cancellationToken).ConfigureAwait(false);
    }
    catch (CosmosException e) when (e.StatusCode == HttpStatusCode.NotFound)
    {
      if (options.Value.BuildIndexOnNotFound)
      {
        stream = await ReadStreamAndBuildIndex(streamId, cancellationToken).ConfigureAwait(false);
      }
      else
      {
        throw new EventStreamNotFoundException(streamId, "Event Stream has not been found!", e);
      }
    }

    return new CosmosEventStream(
      loggerFactory.CreateLogger<CosmosEventStream>(),
      options.Value,
      stream.Resource,
      dbProvider,
      eventTypeProvider,
      idStrategy,
      timeProvider);
  }

  private async Task<ItemResponse<EventStreamIndexEntity>> ReadStreamAndBuildIndex(
    Guid streamId,
    CancellationToken cancellationToken
  )
  {
    // read the stream latest versions
    // QueryDefinition query = new QueryDefinition(
    //   @"SELECT * FROM c
    //   WHERE c.StreamId = @streamId
    //   AND (
    //     c.Version = (SELECT VALUE MAX(c2.Version) FROM c c2 WHERE c2.StreamId = @streamId)
    //     OR c.Version = 0
    //     OR c.Version = (SELECT VALUE MAX(c3.Version) FROM c c3 WHERE c3.StreamId = @streamId AND c.DocumentType = 'Snapshot')
    //   )"
    // ).WithParameter("@streamId", streamId.ToString());

    // var documents = await dbProvider.Container.GetItemQueryIterator<EventStreamDocumentEntity>(query)
    //   .ReadNextAsync(cancellationToken)
    //   .ConfigureAwait(false);
      
    // read document with version = 0
    EventStreamDocumentEntity creationDocument = (await dbProvider.Container
      .GetItemQueryIterator<EventStreamDocumentEntity>(
        new QueryDefinition("SELECT * FROM c WHERE c.StreamId = @streamId AND c.DocumentType = 'Event' AND c.Version = 0")
          .WithParameter("@streamId", streamId.ToString()), 
        requestOptions: new() { PartitionKey = new PartitionKey(streamId.ToString()) }
        ).ReadNextAsync(cancellationToken).ConfigureAwait(false))
      .First();
    
    // read the latest event document
    EventStreamDocumentEntity maxVersionDocument = (await dbProvider.Container
      .GetItemQueryIterator<EventStreamDocumentEntity>(
        new QueryDefinition("SELECT * FROM c WHERE c.StreamId = @streamId AND c.DocumentType = 'Event' ORDER BY c.Version DESC OFFSET 0 LIMIT 1")
          .WithParameter("@streamId", streamId.ToString()), 
        requestOptions: new() { PartitionKey = new PartitionKey(streamId.ToString()) }
        ).ReadNextAsync(cancellationToken).ConfigureAwait(false))
      .First();
    
    // read the latest snapshot document, this document may not exist!
    EventStreamDocumentEntity? snapShotDocument = (await dbProvider.Container
      .GetItemQueryIterator<EventStreamDocumentEntity>(
        new QueryDefinition("SELECT * FROM c WHERE c.StreamId = @streamId AND c.DocumentType = 'Snapshot' ORDER BY c.Version DESC OFFSET 0 LIMIT 1").
          WithParameter("@streamId", streamId.ToString()), 
        requestOptions: new() { PartitionKey = new PartitionKey(streamId.ToString()) }
        ).ReadNextAsync(cancellationToken).ConfigureAwait(false))
      .FirstOrDefault();

    string? tenantId = null;
    // when option is set and the latest document has a tenant id, use it here
    if (options.Value.UpdateTenantIdOnAppend && maxVersionDocument.MetaData?.TenantId is not null)
    {
      tenantId = maxVersionDocument.MetaData.TenantId;
    }
    // if tenant id option is not set, or latest event does not have a tenant id, try to use the first one
    else if (creationDocument.MetaData?.TenantId is not null)
    {
      tenantId = creationDocument.MetaData.TenantId; 
    }
    
    EventStreamIndexEntity index = new()
    {
      StreamId = streamId,
      Created = creationDocument.Time,
      Version = maxVersionDocument.Version,
      NextVersion = maxVersionDocument.Version + 1,
      Updated = maxVersionDocument.Time,
      TargetType = creationDocument.TargetType,
      LatestSnapshotVersion = snapShotDocument?.Version,
      MetaData = new()
      {
        TenantId = tenantId,
      },
    };

    try
    {
      return await dbProvider
        .Container
        .CreateItemAsync(index, new PartitionKey(streamId.ToString()), cancellationToken: cancellationToken)
        .ConfigureAwait(false);
    }
    catch (CosmosException e2) when (e2.StatusCode == HttpStatusCode.Conflict)
    {
      // when already exists reread it from the db
      return await dbProvider.Container
        .ReadItemAsync<EventStreamIndexEntity>(
          IndexDocumentName,
          new(streamId.ToString()),
          cancellationToken: cancellationToken).ConfigureAwait(false);
    }
    catch (CosmosException e)
    {
      throw new EventStreamAlreadyExistsException(streamId, "Event Stream Index already exception when trying to built the index", e);
    }
  }

  public async Task<IEventStream> CreateAsync(
    Guid streamId,
    string targetTypeName,
    CancellationToken cancellationToken = default
  ) =>
    await CreateAsync(streamId,
        targetTypeName,
        null,
        null,
        null,
        null,
        null,
        cancellationToken)
      .ConfigureAwait(false);

  public async Task<IEventStream> CreateAsync(
    Guid streamId,
    string targetTypeName,
    string? tenantId,
    string? userId,
    string? username,
    string? comment,
    Dictionary<string, string>? additionalMetaData,
    CancellationToken cancellationToken = default)
  {
    logger.CreatingEventStream(streamId, targetTypeName);

    EventStreamIndexEntity stream = new()
    {
      StreamId = streamId,
      TargetType = targetTypeName,
      Updated = DateTimeOffset.Now,
      Version = 0,
      NextVersion = 0,
      Created = DateTimeOffset.Now,
      ETag = string.Empty,
      LatestSnapshotVersion = null,
      MetaData = new EventStreamMetaData()
      {
        UserId = userId,
        UserName = username,
        TenantId = tenantId,
        Comment = comment,
        Additional = additionalMetaData
      },
    };

    ItemResponse<EventStreamIndexEntity>? response = await dbProvider.Container.CreateItemAsync(
      stream,
      new PartitionKey(streamId.ToString()),
      cancellationToken: cancellationToken).ConfigureAwait(false);

    return new CosmosEventStream(
      loggerFactory.CreateLogger<CosmosEventStream>(),
      options.Value,
      response.Resource,
      dbProvider,
      eventTypeProvider,
      idStrategy,
      timeProvider);
  }

  public async Task DeleteAsync(Guid streamId, CancellationToken cancellationToken = default)
  {
    logger.DeletingEventStream(streamId);

    PartitionKey partitionKey = new(streamId.ToString());

    // ensure the stream exists before deleting anything
    try
    {
      await dbProvider.Container
        .ReadItemAsync<EventStreamIndexEntity>(IndexDocumentName, partitionKey, cancellationToken: cancellationToken)
        .ConfigureAwait(false);
    }
    catch (CosmosException e) when (e.StatusCode == HttpStatusCode.NotFound)
    {
      throw new EventStreamNotFoundException(streamId, "Event Stream has not been found!", e);
    }

    // all documents of a stream share the same partition key, so we can enumerate and delete them all
    FeedIterator<PartitionDocumentId> iterator = dbProvider.Container.GetItemQueryIterator<PartitionDocumentId>(
      new QueryDefinition("SELECT c.id FROM c"),
      requestOptions: new() { PartitionKey = partitionKey });

    while (iterator.HasMoreResults)
    {
      foreach (PartitionDocumentId document in await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false))
      {
        using ResponseMessage response = await dbProvider.Container
          .DeleteItemStreamAsync(document.Id, partitionKey, cancellationToken: cancellationToken)
          .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
        {
          response.EnsureSuccessStatusCode();
        }
      }
    }

    logger.DeletedEventStream(streamId);
  }

  public async Task<EventStorePage> ReadAsync(EventStoreQuery query, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(query);
    query.Validate();

    return query.MatchesNothing
      ? EventStorePage.Create([], query)
      : await new CosmosCrossStreamReader(dbProvider.Container, options.Value)
        .ReadAsync(query, cancellationToken)
        .ConfigureAwait(false);
  }

  public async Task<long> CountAsync(EventStoreFilter filter, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(filter);

    return filter.MatchesNothing
      ? 0
      : await new CosmosCrossStreamReader(dbProvider.Container, options.Value)
        .CountAsync(filter, cancellationToken)
        .ConfigureAwait(false);
  }

  private sealed class PartitionDocumentId
  {
    [Newtonsoft.Json.JsonProperty("id")]
    public string Id { get; init; } = string.Empty;
  }
}
