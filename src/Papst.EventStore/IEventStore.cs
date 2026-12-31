namespace Papst.EventStore;

public interface IEventStore
{
  /// <summary>
  /// Reads a <see cref="IEventStream"/> Async
  /// </summary>
  /// <param name="streamId">Id of the Stream</param>
  /// <param name="cancellationToken"></param>
  /// <returns></returns>
  /// <exception cref="Exceptions.EventStreamNotFoundException"></exception>
  /// <exception cref="Exceptions.EventStreamVersionMismatchException"></exception>
  Task<IEventStream> GetAsync(
    Guid streamId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Reads an existing <see cref="ILowLevelEventStream"/> Async.
  /// The low-level stream allows appending events as raw <see cref="Newtonsoft.Json.Linq.JObject"/> without compile-time type information.
  /// </summary>
  /// <param name="streamId">Id of the Stream</param>
  /// <param name="cancellationToken"></param>
  /// <returns></returns>
  /// <exception cref="Exceptions.EventStreamNotFoundException"></exception>
  Task<ILowLevelEventStream> GetLowLevelAsync(
    Guid streamId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Creates a new empty <see cref="IEventStream"/> Async
  /// </summary>
  /// <param name="streamId">The StreamId</param>
  /// <param name="targetTypeName">The Name of the Target Type</param>
  /// <param name="cancellationToken"></param>
  /// <exception cref="Exceptions.EventStreamAlreadyExistsException">Thrown when the StreamId is already taken</exception>
  /// <returns></returns>
  Task<IEventStream> CreateAsync(
    Guid streamId,
    string targetTypeName,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Creates a new empty <see cref="IEventStream"/> with MetaData
  /// </summary>
  /// <param name="streamId">The Stream Id</param>
  /// <param name="targetTypeName">The name of the Target Type</param>
  /// <param name="tenantId">The tenant id</param>
  /// <param name="userId">the creating user Id</param>
  /// <param name="username">the creating username</param>
  /// <param name="comment">A Stream wide comment</param>
  /// <param name="additionalMetaData">Additional Meta Data</param>
  /// <param name="cancellationToken"></param>
  /// <exception cref="Exceptions.EventStreamAlreadyExistsException">Thrown when the StreamId is already taken</exception>
  /// <returns></returns>
  Task<IEventStream> CreateAsync(
    Guid streamId,
    string targetTypeName,
    string? tenantId,
    string? userId,
    string? username,
    string? comment,
    Dictionary<string, string>? additionalMetaData,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Permanently deletes an <see cref="IEventStream"/> and all of its documents from the store.
  /// </summary>
  /// <param name="streamId">Id of the Stream to delete</param>
  /// <param name="cancellationToken"></param>
  /// <exception cref="Exceptions.EventStreamNotFoundException">Thrown when the Stream does not exist</exception>
  /// <returns></returns>
  Task DeleteAsync(
    Guid streamId,
    CancellationToken cancellationToken = default);

  /// <summary>
  /// Reads a page of Events over multiple Streams in chronological order: by <see cref="Documents.EventStreamDocument.Time"/>
  /// as UTC instant, then Stream Id, then Version. The order of Stream Ids with equal time can differ between stores.
  /// <para>
  /// The time is taken from the clock of the writer, so an Event can be committed after others with a later time.
  /// Do not use this method as a subscription: a reader that already passed that time will not see the Event.
  /// </para>
  /// </summary>
  /// <param name="query">Filters, size and start of the page</param>
  /// <param name="cancellationToken"></param>
  /// <exception cref="NotSupportedException">Thrown when the store does not support reading over multiple Streams</exception>
  /// <returns></returns>
  Task<EventStorePage> ReadAsync(
    EventStoreQuery query,
    CancellationToken cancellationToken = default)
    => throw new NotSupportedException($"{GetType().Name} does not support reading over multiple Streams.");

  /// <summary>
  /// Counts all Events matching <paramref name="filter"/>.
  /// A <see cref="EventStoreQuery"/> can be passed as well, its page size, position and direction are ignored.
  /// Events appended after counting are not included, so use <see cref="EventStorePage.HasMore"/> to detect the last page.
  /// </summary>
  /// <param name="filter"></param>
  /// <param name="cancellationToken"></param>
  /// <exception cref="NotSupportedException">Thrown when the store does not support reading over multiple Streams</exception>
  /// <returns></returns>
  Task<long> CountAsync(
    EventStoreFilter filter,
    CancellationToken cancellationToken = default)
    => throw new NotSupportedException($"{GetType().Name} does not support counting over multiple Streams.");
}
