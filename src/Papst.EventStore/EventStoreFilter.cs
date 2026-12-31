using System.Linq.Expressions;
using Papst.EventStore.Documents;

namespace Papst.EventStore;

/// <summary>
/// Selects events over multiple streams of an <see cref="IEventStore"/>.
/// All filters are optional and are combined with AND. Snapshots never match.
/// </summary>
public record EventStoreFilter
{
  /// <summary>
  /// Ids of the Streams to include. <c>null</c> includes all Streams, an empty collection matches nothing.
  /// Ids of Streams that do not exist are ignored.
  /// </summary>
  public IReadOnlyCollection<Guid>? StreamIds { get; init; }

  /// <summary>
  /// Names of the Events to include. <c>null</c> includes all Events, an empty collection matches nothing.
  /// The names are matched exactly; when an event has several registered names, pass every name it has been written with.
  /// </summary>
  public IReadOnlyCollection<string>? EventNames { get; init; }

  /// <summary>
  /// Condition on the Meta Data of the Stream (<see cref="IEventStream.MetaData"/>), not on the Meta Data of its Events.
  /// Stores translate the expression to a database query, so it must only use operations the database supports.
  /// </summary>
  public Expression<Func<EventStreamMetaData, bool>>? StreamFilter { get; init; }

  /// <summary>
  /// True when an empty <see cref="StreamIds"/> or <see cref="EventNames"/> collection rules out any match
  /// </summary>
  public bool MatchesNothing => StreamIds is { Count: 0 } || EventNames is { Count: 0 };
}
