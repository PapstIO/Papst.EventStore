using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Papst.EventStore.Documents;
using Papst.EventStore.EntityFrameworkCore.Database;

namespace Papst.EventStore.EntityFrameworkCore;

/// <summary>
/// Builds the database queries that read and count events over multiple streams
/// </summary>
internal static class CrossStreamQuery
{
  /// <summary>
  /// All events matching <paramref name="filter"/>, without order
  /// </summary>
  public static async Task<IQueryable<EventStreamDocumentEntity>> FilterAsync(
    EventStoreDbContext dbContext,
    EventStoreFilter filter,
    CancellationToken cancellationToken)
  {
    IQueryable<EventStreamDocumentEntity> documents = dbContext.Documents
      .AsNoTracking()
      .Where(doc => doc.Type == EventStreamDocumentEntityType.Event);

    if (filter.EventNames is not null)
    {
      List<string> names = [.. filter.EventNames];
      documents = documents.Where(doc => names.Contains(doc.Name));
    }

    if (filter.StreamIds is not null)
    {
      List<Guid> ids = [.. filter.StreamIds];
      documents = documents.Where(doc => ids.Contains(doc.StreamId));
    }

    if (filter.StreamFilter is null)
    {
      return documents;
    }

    if (StreamFilterTranslator.TryTranslate(filter.StreamFilter, out Expression<Func<EventStreamEntity, bool>>? streamFilter))
    {
      IQueryable<Guid> streams = dbContext.Streams.Where(streamFilter).Select(stream => stream.StreamId);
      return documents.Where(doc => streams.Contains(doc.StreamId));
    }

    List<Guid> matchingIds = await FindStreamsInMemoryAsync(dbContext, filter, cancellationToken).ConfigureAwait(false);
    return documents.Where(doc => matchingIds.Contains(doc.StreamId));
  }

  /// <summary>
  /// The page requested by <paramref name="query"/>, with one additional event if there are more
  /// </summary>
  public static IQueryable<EventStreamDocumentEntity> Page(IQueryable<EventStreamDocumentEntity> documents, EventStoreQuery query)
  {
    if (query.After is { } after)
    {
      DateTimeOffset time = after.Time;
      Guid streamId = after.StreamId;
      ulong version = after.Version;

      // does not compare the time for equality: the InMemory provider only treats equal times with equal offset as equal
      documents = query.Descending
        ? documents.Where(doc => doc.Time <= time && (doc.Time < time
          || doc.StreamId.CompareTo(streamId) < 0
          || (doc.StreamId == streamId && doc.Version < version)))
        : documents.Where(doc => doc.Time >= time && (doc.Time > time
          || doc.StreamId.CompareTo(streamId) > 0
          || (doc.StreamId == streamId && doc.Version > version)));
    }

    documents = query.Descending
      ? documents.OrderByDescending(doc => doc.Time).ThenByDescending(doc => doc.StreamId).ThenByDescending(doc => doc.Version)
      : documents.OrderBy(doc => doc.Time).ThenBy(doc => doc.StreamId).ThenBy(doc => doc.Version);

    return query.Count == int.MaxValue ? documents : documents.Take(query.Count + 1);
  }

  /// <summary>
  /// Evaluates conditions the database cannot, by loading the meta data (but not the events) of the streams
  /// </summary>
  private static async Task<List<Guid>> FindStreamsInMemoryAsync(
    EventStoreDbContext dbContext,
    EventStoreFilter filter,
    CancellationToken cancellationToken)
  {
    IQueryable<EventStreamEntity> streams = dbContext.Streams.AsNoTracking();
    if (filter.StreamIds is not null)
    {
      List<Guid> ids = [.. filter.StreamIds];
      streams = streams.Where(stream => ids.Contains(stream.StreamId));
    }

    Func<EventStreamMetaData, bool> matches = filter.StreamFilter!.Compile();
    List<Guid> result = [];
    await foreach (EventStreamEntity stream in streams.AsAsyncEnumerable()
                     .WithCancellation(cancellationToken).ConfigureAwait(false))
    {
      if (matches(StreamMetaDataMapper.Map(stream)))
      {
        result.Add(stream.StreamId);
      }
    }

    return result;
  }
}
