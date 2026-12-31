using System.Runtime.CompilerServices;
using Papst.EventStore.Documents;

namespace Papst.EventStore.AzureCosmos;

/// <summary>
/// Restores the chronological order of events read from Cosmos DB.
/// The time is stored as text including its UTC offset, so the database orders events by the local time of their writer.
/// </summary>
internal static class ChronologicalOrder
{
  /// <summary>
  /// Orders events by <see cref="EventStreamPosition"/>. Holds an event back until no event that is still to be read
  /// can precede it, which is known because all offsets are within the given range.
  /// </summary>
  /// <param name="source">Events ordered by local time in reading direction</param>
  /// <param name="descending">The reading direction</param>
  /// <param name="minOffset">Smallest UTC offset of the events</param>
  /// <param name="maxOffset">Largest UTC offset of the events</param>
  /// <param name="cancellationToken"></param>
  public static async IAsyncEnumerable<EventStreamDocument> RestoreAsync(
    IAsyncEnumerable<EventStreamDocument> source,
    bool descending,
    TimeSpan minOffset,
    TimeSpan maxOffset,
    [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    PriorityQueue<EventStreamDocument, EventStreamPosition> pending = new(CreateComparer(descending));
    await foreach (EventStreamDocument document in source.WithCancellation(cancellationToken).ConfigureAwait(false))
    {
      // the earliest (descending: latest) instant that this and all following events can have
      long limit = document.Time.Ticks - (descending ? minOffset : maxOffset).Ticks;
      while (pending.TryPeek(out EventStreamDocument? next, out _)
        && (descending ? next.Time.UtcTicks > limit : next.Time.UtcTicks < limit))
      {
        yield return pending.Dequeue();
      }

      pending.Enqueue(document, EventStreamPosition.Of(document));
    }

    while (pending.TryDequeue(out EventStreamDocument? document, out _))
    {
      yield return document;
    }
  }

  /// <summary>
  /// Merges multiple sources, each ordered by <see cref="EventStreamPosition"/> in reading direction
  /// </summary>
  public static async IAsyncEnumerable<EventStreamDocument> MergeAsync(
    IReadOnlyCollection<IAsyncEnumerable<EventStreamDocument>> sources,
    bool descending,
    [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    List<IAsyncEnumerator<EventStreamDocument>> enumerators =
      [.. sources.Select(source => source.GetAsyncEnumerator(cancellationToken))];
    try
    {
      PriorityQueue<IAsyncEnumerator<EventStreamDocument>, EventStreamPosition> heads = new(CreateComparer(descending));
      foreach (IAsyncEnumerator<EventStreamDocument> enumerator in enumerators)
      {
        if (await enumerator.MoveNextAsync().ConfigureAwait(false))
        {
          heads.Enqueue(enumerator, EventStreamPosition.Of(enumerator.Current));
        }
      }

      while (heads.TryDequeue(out IAsyncEnumerator<EventStreamDocument>? enumerator, out _))
      {
        yield return enumerator.Current;
        if (await enumerator.MoveNextAsync().ConfigureAwait(false))
        {
          heads.Enqueue(enumerator, EventStreamPosition.Of(enumerator.Current));
        }
      }
    }
    finally
    {
      foreach (IAsyncEnumerator<EventStreamDocument> enumerator in enumerators)
      {
        await enumerator.DisposeAsync().ConfigureAwait(false);
      }
    }
  }

  private static Comparer<EventStreamPosition> CreateComparer(bool descending) => descending
    ? Comparer<EventStreamPosition>.Create((x, y) => y.CompareTo(x))
    : Comparer<EventStreamPosition>.Default;
}
