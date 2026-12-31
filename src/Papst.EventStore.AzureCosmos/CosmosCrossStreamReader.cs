using System.Runtime.CompilerServices;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Papst.EventStore.AzureCosmos.Database;
using Papst.EventStore.Documents;

namespace Papst.EventStore.AzureCosmos;

/// <summary>
/// Reads and counts events over multiple streams
/// </summary>
internal sealed class CosmosCrossStreamReader(Container container, CosmosEventStoreOptions options)
{
  /// <summary>
  /// Limits the length of the query text, which contains the ids
  /// </summary>
  internal const int MaxStreamIdsPerQuery = 1_000;

  /// <summary>
  /// Smallest number of documents to request at once while events have to be reordered,
  /// because many more than the requested events may have to be read
  /// </summary>
  private const int MinReorderBatchSize = 100;

  public async Task<EventStorePage> ReadAsync(EventStoreQuery query, CancellationToken cancellationToken)
  {
    IReadOnlyList<Guid[]?> chunks = await FindStreamsAsync(query, cancellationToken).ConfigureAwait(false);
    IAsyncEnumerable<EventStreamDocument> events = ChronologicalOrder.MergeAsync(
      [.. chunks.Select(ids => ReadChunkAsync(ids, query, cancellationToken))],
      query.Descending,
      cancellationToken);

    List<EventStreamDocument> documents = [];
    await foreach (EventStreamDocument document in events.ConfigureAwait(false))
    {
      if (!IsAfterPosition(document, query))
      {
        continue;
      }

      documents.Add(document);
      if (documents.Count > query.Count)
      {
        break;
      }
    }

    return EventStorePage.Create(documents, query);
  }

  public async Task<long> CountAsync(EventStoreFilter filter, CancellationToken cancellationToken)
  {
    long count = 0;
    foreach (Guid[]? ids in await FindStreamsAsync(filter, cancellationToken).ConfigureAwait(false))
    {
      count += await FilterEvents(ids, filter).CountAsync(cancellationToken).ConfigureAwait(false);
    }

    return count;
  }

  /// <summary>
  /// The ids of the streams to query, in chunks. A single <c>null</c> chunk stands for all streams.
  /// </summary>
  private async Task<IReadOnlyList<Guid[]?>> FindStreamsAsync(EventStoreFilter filter, CancellationToken cancellationToken)
  {
    IReadOnlyList<Guid[]?> requested = filter.StreamIds is null
      ? [null]
      : [.. filter.StreamIds.Distinct().Chunk(MaxStreamIdsPerQuery)];
    if (filter.StreamFilter is null)
    {
      return requested;
    }

    List<Guid> matching = [];
    foreach (Guid[]? ids in requested)
    {
      using FeedIterator<Guid> iterator = FilterStreams(ids, filter).ToFeedIterator();
      while (iterator.HasMoreResults)
      {
        matching.AddRange(await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false));
      }
    }

    return [.. matching.Chunk(MaxStreamIdsPerQuery)];
  }

  internal IQueryable<Guid> FilterStreams(Guid[]? ids, EventStoreFilter filter)
  {
    IQueryable<EventStreamIndexEntity> streams = container
      .GetItemLinqQueryable<EventStreamIndexEntity>()
      .Where(index => index.DocumentType == EventStreamDocumentType.Index);
    if (ids is not null)
    {
      List<Guid> streamIds = [.. ids];
      streams = streams.Where(index => streamIds.Contains(index.StreamId));
    }

    return streams.Where(StreamFilterTranslator.Translate(filter.StreamFilter!)).Select(index => index.StreamId);
  }

  private IQueryable<EventStreamDocumentEntity> FilterEvents(
    Guid[]? ids,
    EventStoreFilter filter,
    QueryRequestOptions? requestOptions = null)
  {
    IQueryable<EventStreamDocumentEntity> events = container
      .GetItemLinqQueryable<EventStreamDocumentEntity>(requestOptions: requestOptions)
      .Where(doc => doc.DocumentType == EventStreamDocumentType.Event);

    // a List is translated to an IN clause, an array would bind to the span based Contains
    if (ids is not null)
    {
      List<Guid> streamIds = [.. ids];
      events = events.Where(doc => streamIds.Contains(doc.StreamId));
    }

    if (filter.EventNames is not null)
    {
      List<string> names = [.. filter.EventNames];
      events = events.Where(doc => names.Contains(doc.Name));
    }

    return events;
  }

  /// <summary>
  /// Query for the events in the order of their local time, starting early enough to include every event after the position
  /// </summary>
  internal IQueryable<EventStreamDocumentEntity> OrderEvents(Guid[]? ids, EventStoreQuery query)
  {
    int batchSize = query.Count == int.MaxValue ? -1 : query.Count + 1;
    if (batchSize > 0 && options.MinTimeOffset != options.MaxTimeOffset)
    {
      batchSize = Math.Max(batchSize, MinReorderBatchSize);
    }

    IQueryable<EventStreamDocumentEntity> events = FilterEvents(ids, query, new() { MaxItemCount = batchSize });
    if (query.After is { } after)
    {
      // Compared as text, so this is a local time. The additional tick makes the text of the offset irrelevant.
      if (query.Descending)
      {
        DateTimeOffset end = AddClamped(after.Time, options.MaxTimeOffset.Ticks + 1);
        events = events.Where(doc => doc.Time <= end);
      }
      else
      {
        DateTimeOffset start = AddClamped(after.Time, options.MinTimeOffset.Ticks - 1);
        events = events.Where(doc => doc.Time >= start);
      }
    }

    return query.Descending ? events.OrderByDescending(doc => doc.Time) : events.OrderBy(doc => doc.Time);
  }

  private IAsyncEnumerable<EventStreamDocument> ReadChunkAsync(
    Guid[]? ids,
    EventStoreQuery query,
    CancellationToken cancellationToken) => ChronologicalOrder.RestoreAsync(
    EnumerateAsync(OrderEvents(ids, query), cancellationToken),
    query.Descending,
    options.MinTimeOffset,
    options.MaxTimeOffset,
    cancellationToken);

  private static async IAsyncEnumerable<EventStreamDocument> EnumerateAsync(
    IQueryable<EventStreamDocumentEntity> query,
    [EnumeratorCancellation] CancellationToken cancellationToken)
  {
    using FeedIterator<EventStreamDocumentEntity> iterator = query.ToFeedIterator();
    while (iterator.HasMoreResults)
    {
      foreach (EventStreamDocumentEntity document in await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false))
      {
        yield return CosmosEventStream.Map(document);
      }
    }
  }

  private static bool IsAfterPosition(EventStreamDocument document, EventStoreQuery query)
  {
    if (query.After is null)
    {
      return true;
    }

    int comparison = EventStreamPosition.Of(document).CompareTo(query.After);
    return query.Descending ? comparison < 0 : comparison > 0;
  }

  private static DateTimeOffset AddClamped(DateTimeOffset time, long ticks) => new(
    Math.Clamp(time.UtcTicks + ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks),
    TimeSpan.Zero);
}
