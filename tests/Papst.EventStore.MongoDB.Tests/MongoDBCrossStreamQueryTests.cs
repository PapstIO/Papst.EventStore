using System;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Papst.EventStore.Documents;
using Shouldly;
using Xunit;

namespace Papst.EventStore.MongoDB.Tests;

/// <summary>
/// Tests that do not need a database
/// </summary>
public class MongoDBCrossStreamQueryTests
{
  private static readonly DateTimeOffset _time = new(2026, 1, 1, 14, 0, 0, TimeSpan.FromHours(2));

  public MongoDBCrossStreamQueryTests() => MongoDBEventStore.RegisterConventions();

  private static RenderArgs<T> Args<T>() => new(BsonSerializer.LookupSerializer<T>(), BsonSerializer.SerializerRegistry);

  [Fact]
  public void Time_ShouldBeStoredWithUtcField()
  {
    // the order of events relies on the representation chosen by the driver
    BsonDocument document = new EventStreamDocument { Time = _time }.ToBsonDocument();

    document["Time"]["DateTime"].ToUniversalTime().ShouldBe(_time.UtcDateTime);
  }

  [Theory]
  [InlineData(false, "$gt", "\"$gt\" : 3", 1)]
  [InlineData(true, "$lt", "\"$gte\" : 0, \"$lt\" : 3", -1)]
  public void Page_ShouldContinueAfterPosition(bool descending, string comparison, string version, int direction)
  {
    Guid streamId = Guid.NewGuid();
    EventStoreQuery query = new()
    {
      Count = 1, Descending = descending, EventNames = ["A"], After = new(_time, streamId, 3)
    };

    string filter = MongoDBCrossStreamQuery.Page([streamId], query).Render(Args<EventStreamDocument>()).ToJson();
    BsonDocument sort = MongoDBCrossStreamQuery.Sort(descending).Render(Args<EventStreamDocument>());

    filter.ShouldContain($"\"Time.DateTime\" : {{ \"{comparison}\" : {{ \"$date\" : \"2026-01-01T12:00:00Z\" }} }}");
    filter.ShouldContain($"\"StreamId\" : {{ \"{comparison}\" : \"{streamId}\" }}");
    filter.ShouldContain($"\"Version\" : {{ {version} }}");
    filter.ShouldContain("\"Name\" : { \"$in\" : [\"A\"] }");
    sort.ShouldBe(new BsonDocument { { "Time.DateTime", direction }, { "StreamId", direction }, { "Version", direction } });
  }

  [Fact]
  public void Streams_ShouldTranslateMetaData()
  {
    string filter = MongoDBCrossStreamQuery.Streams(new()
    {
      StreamIds = [Guid.Empty],
      StreamFilter = m => m.TenantId == "T" && m.Additional!.ContainsKey("Region") && m.Additional["Region"] == "EU"
    }).Render(Args<MongoEventStreamMetadata>()).ToJson();

    filter.ShouldContain($"\"_id\" : {{ \"$in\" : [\"{Guid.Empty}\"] }}");
    filter.ShouldContain("\"MetaData.TenantId\" : \"T\"");
    filter.ShouldContain("\"MetaData.Additional.Region\" : \"EU\"");
  }
}
