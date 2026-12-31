namespace Papst.EventStore.AzureCosmos;

public class CosmosEventStoreOptions
{
  /// <summary>
  /// Count of retries when two parties are updating the same stream to avoid concurrency issues
  /// </summary>
  public int ConcurrencyRetryCount { get; set; } = 3;
  
  /// <summary>
  /// Whether to try to build the index for an existing stream, when no index is found
  /// or to return a <see cref="Papst.EventStore.Exceptions.EventStreamNotFoundException"/>
  /// </summary>
  public bool BuildIndexOnNotFound { get; set; }
  
  /// <summary>
  /// Flag if the Tenant Id of the Stream Meta Data should be updated when appending a new event
  /// </summary>
  public bool UpdateTenantIdOnAppend { get; set; } = true;

  /// <summary>
  /// Smallest UTC offset the Time of any stored event has been written with.
  /// Cosmos DB orders events by their local time, so reading over multiple streams has to read further than the requested
  /// page to restore the chronological order. The default covers all time zones. Narrow the range to the time zones of
  /// all writers to read fewer documents, e.g. set both offsets to zero when all events have been written in UTC.
  /// Events outside of the range can be returned in wrong order or be skipped.
  /// </summary>
  public TimeSpan MinTimeOffset { get; set; } = TimeSpan.FromHours(-12);

  /// <summary>
  /// Largest UTC offset the Time of any stored event has been written with, see <see cref="MinTimeOffset"/>
  /// </summary>
  public TimeSpan MaxTimeOffset { get; set; } = TimeSpan.FromHours(14);
}
