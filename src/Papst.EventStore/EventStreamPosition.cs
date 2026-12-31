using Papst.EventStore.Documents;

namespace Papst.EventStore;

/// <summary>
/// Position of an Event in the chronological order over all Streams:
/// by <see cref="Time"/> as UTC instant, then <see cref="StreamId"/>, then <see cref="Version"/>.
/// </summary>
/// <param name="Time">The Time of the Event</param>
/// <param name="StreamId">The Stream the Event belongs to</param>
/// <param name="Version">The Version of the Event in its Stream</param>
public sealed record EventStreamPosition(DateTimeOffset Time, Guid StreamId, ulong Version) : IComparable<EventStreamPosition>
{
  /// <summary>
  /// The position of a <see cref="EventStreamDocument"/>
  /// </summary>
  public static EventStreamPosition Of(EventStreamDocument document)
  {
    ArgumentNullException.ThrowIfNull(document);
    return new(document.Time, document.StreamId, document.Version);
  }

  /// <inheritdoc />
  public int CompareTo(EventStreamPosition? other)
  {
    if (other is null)
    {
      return 1;
    }

    int result = Time.CompareTo(other.Time);
    if (result == 0)
    {
      result = StreamId.CompareTo(other.StreamId);
    }

    return result == 0 ? Version.CompareTo(other.Version) : result;
  }
}
