namespace Papst.EventStore;

/// <summary>
/// Requests one page of the events matching an <see cref="EventStoreFilter"/>, in chronological order
/// </summary>
public sealed record EventStoreQuery : EventStoreFilter
{
  /// <summary>
  /// The maximum number of Events on the page, at least 1
  /// </summary>
  public required int Count { get; init; }

  /// <summary>
  /// Continue after this position in reading direction, usually the <see cref="EventStorePage.Position"/> of the previous page.
  /// <c>null</c> starts with the oldest Event, or with the newest when <see cref="Descending"/> is set.
  /// </summary>
  public EventStreamPosition? After { get; init; }

  /// <summary>
  /// Read from the newest to the oldest Event
  /// </summary>
  public bool Descending { get; init; }

  /// <summary>
  /// Verifies the values of the query
  /// </summary>
  /// <exception cref="ArgumentOutOfRangeException">Thrown when <see cref="Count"/> is less than 1</exception>
  public void Validate() => ArgumentOutOfRangeException.ThrowIfLessThan(Count, 1);
}
