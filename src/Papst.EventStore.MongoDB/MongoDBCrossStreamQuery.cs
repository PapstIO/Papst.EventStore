using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using MongoDB.Driver;
using Papst.EventStore.Documents;

namespace Papst.EventStore.MongoDB;

/// <summary>
/// Builds the database queries that read and count events over multiple streams
/// </summary>
internal static class MongoDBCrossStreamQuery
{
  /// <summary>
  /// The driver stores a <see cref="DateTimeOffset"/> as document, this field contains the UTC time in milliseconds.
  /// Events within the same millisecond are ordered by stream and version.
  /// </summary>
  private const string UtcTime = nameof(EventStreamDocument.Time) + ".DateTime";

  private static FilterDefinitionBuilder<EventStreamDocument> Where => Builders<EventStreamDocument>.Filter;

  public static IndexKeysDefinition<EventStreamDocument> ChronologicalIndex => Builders<EventStreamDocument>.IndexKeys
    .Ascending(UtcTime)
    .Ascending(doc => doc.StreamId)
    .Ascending(doc => doc.Version);

  public static SortDefinition<EventStreamDocument> Sort(bool descending) => descending
    ? Builders<EventStreamDocument>.Sort.Descending(UtcTime).Descending(doc => doc.StreamId).Descending(doc => doc.Version)
    : Builders<EventStreamDocument>.Sort.Ascending(UtcTime).Ascending(doc => doc.StreamId).Ascending(doc => doc.Version);

  /// <summary>
  /// The streams with matching meta data
  /// </summary>
  public static FilterDefinition<MongoEventStreamMetadata> Streams(EventStoreFilter filter)
  {
    ParameterExpression stream = Expression.Parameter(typeof(MongoEventStreamMetadata), "stream");
    Expression body = new ParameterReplacer(
      filter.StreamFilter!.Parameters[0],
      Expression.Property(stream, nameof(MongoEventStreamMetadata.MetaData))).Visit(filter.StreamFilter.Body);
    FilterDefinition<MongoEventStreamMetadata> condition =
      Expression.Lambda<Func<MongoEventStreamMetadata, bool>>(body, stream);

    return filter.StreamIds is null
      ? condition
      : Builders<MongoEventStreamMetadata>.Filter.In(metadata => metadata.StreamId, filter.StreamIds) & condition;
  }

  /// <summary>
  /// All matching events of the given streams, or of all streams when <paramref name="streamIds"/> is null
  /// </summary>
  public static FilterDefinition<EventStreamDocument> Filter(IReadOnlyCollection<Guid>? streamIds, EventStoreFilter filter)
  {
    FilterDefinition<EventStreamDocument> result = Where.Eq(doc => doc.DocumentType, EventStreamDocumentType.Event);
    if (streamIds is not null)
    {
      result &= Where.In(doc => doc.StreamId, streamIds);
    }

    if (filter.EventNames is not null)
    {
      result &= Where.In(doc => doc.Name, filter.EventNames);
    }

    return result;
  }

  /// <summary>
  /// All matching events after the position of <paramref name="query"/>
  /// </summary>
  public static FilterDefinition<EventStreamDocument> Page(IReadOnlyCollection<Guid>? streamIds, EventStoreQuery query)
  {
    FilterDefinition<EventStreamDocument> filter = Filter(streamIds, query);
    if (query.After is not { } after)
    {
      return filter;
    }

    DateTime time = after.Time.UtcDateTime;
    FilterDefinition<EventStreamDocument> sameTime = Where.Eq(UtcTime, time);
    FilterDefinition<EventStreamDocument> sameStream = sameTime & Where.Eq(doc => doc.StreamId, after.StreamId);

    return filter & (query.Descending
      ? Where.Lt(UtcTime, time)
        | (sameTime & Where.Lt(doc => doc.StreamId, after.StreamId))
        | (sameStream & Where.Lt(doc => doc.Version, after.Version))
      : Where.Gt(UtcTime, time)
        | (sameTime & Where.Gt(doc => doc.StreamId, after.StreamId))
        | (sameStream & Where.Gt(doc => doc.Version, after.Version)));
  }

  private sealed class ParameterReplacer(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
  {
    protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? replacement : node;
  }
}
