using System.Linq;
using Papst.EventStore.Documents;

namespace Papst.EventStore;

/// <summary>
/// A page of Events read over multiple Streams
/// </summary>
/// <param name="Documents">The Events in the requested order</param>
/// <param name="Position">
/// Position of the last Event, or the requested <see cref="EventStoreQuery.After"/> when the page is empty.
/// Use it as <see cref="EventStoreQuery.After"/> to read the next page.
/// </param>
/// <param name="HasMore">Whether there have been more Events after this page when it was read</param>
public sealed record EventStorePage(
  IReadOnlyList<EventStreamDocument> Documents,
  EventStreamPosition? Position,
  bool HasMore)
{
  /// <summary>
  /// Creates the page for <paramref name="query"/>
  /// </summary>
  /// <param name="documents">
  /// The ordered Events after the requested position. Stores pass up to one more than
  /// <see cref="EventStoreQuery.Count"/>, to detect whether there are more.
  /// </param>
  /// <param name="query">The query the Events have been read with</param>
  public static EventStorePage Create(IReadOnlyList<EventStreamDocument> documents, EventStoreQuery query)
  {
    ArgumentNullException.ThrowIfNull(documents);
    ArgumentNullException.ThrowIfNull(query);

    bool hasMore = documents.Count > query.Count;
    IReadOnlyList<EventStreamDocument> page = hasMore ? documents.Take(query.Count).ToList() : documents;
    return new(page, page.Count == 0 ? query.After : EventStreamPosition.Of(page[^1]), hasMore);
  }

  /// <summary>
  /// Creates the page for <paramref name="query"/> by ordering all matching Events in memory.
  /// For stores without a database that can order them.
  /// </summary>
  /// <param name="documents">All Events matching the filters of the query, in any order</param>
  /// <param name="query">The query the Events have been read with</param>
  public static EventStorePage CreateFromUnordered(IEnumerable<EventStreamDocument> documents, EventStoreQuery query)
  {
    ArgumentNullException.ThrowIfNull(documents);
    ArgumentNullException.ThrowIfNull(query);

    IEnumerable<EventStreamDocument> remaining = query.After is null
      ? documents
      : documents.Where(doc =>
      {
        int comparison = EventStreamPosition.Of(doc).CompareTo(query.After);
        return query.Descending ? comparison < 0 : comparison > 0;
      });
    IEnumerable<EventStreamDocument> ordered = query.Descending
      ? remaining.OrderByDescending(EventStreamPosition.Of)
      : remaining.OrderBy(EventStreamPosition.Of);

    // Count + 1 would overflow for int.MaxValue
    return Create(ordered.Take(query.Count).Concat(ordered.Skip(query.Count).Take(1)).ToList(), query);
  }
}
