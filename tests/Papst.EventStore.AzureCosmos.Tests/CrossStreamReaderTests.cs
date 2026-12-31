using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Papst.EventStore.Documents;
using Shouldly;
using Xunit;

namespace Papst.EventStore.AzureCosmos.Tests;

/// <summary>
/// Tests that do not need a database
/// </summary>
public class CrossStreamReaderTests
{
  private static readonly DateTimeOffset _start = new(2026, 10, 25, 0, 0, 0, TimeSpan.Zero);

  private static EventStreamDocument Document(DateTimeOffset utc, double offsetHours, Guid? streamId = null, ulong version = 0) => new()
  {
    Id = Guid.NewGuid(),
    StreamId = streamId ?? Guid.NewGuid(),
    Version = version,
    Time = utc.ToOffset(TimeSpan.FromHours(offsetHours))
  };

  private static async Task<List<EventStreamDocument>> RestoreAsync(
    IEnumerable<EventStreamDocument> documents, bool descending, double minOffset, double maxOffset)
  {
    // same order as the database
    IEnumerable<EventStreamDocument> stored = descending
      ? documents.OrderByDescending(d => d.Time.DateTime)
      : documents.OrderBy(d => d.Time.DateTime);
    return await ChronologicalOrder.RestoreAsync(
        stored.ToAsyncEnumerable(), descending, TimeSpan.FromHours(minOffset), TimeSpan.FromHours(maxOffset))
      .ToListAsync(TestContext.Current.CancellationToken);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task RestoreAsync_ShouldOrderByInstant_WhenOffsetsDiffer(bool descending)
  {
    Random random = new(42);
    double[] offsets = [-12, -5, 0, 1, 2, 5.5, 14];
    List<EventStreamDocument> expected = [.. Enumerable.Range(0, 2_000)
      .Select(i => Document(_start.AddMinutes(random.Next(0, 10_000)), offsets[random.Next(offsets.Length)]))
      .OrderBy(EventStreamPosition.Of)];
    if (descending)
    {
      expected.Reverse();
    }

    (await RestoreAsync(expected, descending, -12, 14)).ShouldBe(expected);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task RestoreAsync_ShouldOrderByInstant_WhenDaylightSavingTimeEnds(bool descending)
  {
    // 03:00 +02:00 becomes 02:00 +01:00 at 01:00 UTC, so the local times overlap
    List<EventStreamDocument> expected =
      [.. Enumerable.Range(0, 24).Select(i => Document(_start.AddMinutes(i * 5), i * 5 < 60 ? 2 : 1))];
    if (descending)
    {
      expected.Reverse();
    }

    (await RestoreAsync(expected, descending, 1, 2)).ShouldBe(expected);
  }

  [Fact]
  public async Task RestoreAsync_ShouldNotReadAhead_WhenOffsetIsFixed()
  {
    int read = 0;
    var source = Enumerable.Range(0, 100)
      .Select(i => { read++; return Document(_start.AddMinutes(i), 0); })
      .ToAsyncEnumerable();

    await ChronologicalOrder.RestoreAsync(source, false, TimeSpan.Zero, TimeSpan.Zero)
      .Take(10).ToListAsync(TestContext.Current.CancellationToken);

    read.ShouldBe(11);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task RestoreAsync_ShouldOrderByStreamAndVersion_WhenTimesAreEqual(bool descending)
  {
    Guid stream = Guid.NewGuid();
    List<EventStreamDocument> expected = [.. Enumerable.Range(0, 5)
      .Select(i => Document(_start, 0, stream, (ulong)i))
      .Concat(Enumerable.Range(0, 5).Select(_ => Document(_start, 0)))
      .OrderBy(EventStreamPosition.Of)];
    if (descending)
    {
      expected.Reverse();
    }

    (await RestoreAsync(expected.OrderBy(d => d.Id), descending, 0, 0)).ShouldBe(expected);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task MergeAsync_ShouldInterleaveSources(bool descending)
  {
    List<EventStreamDocument> expected = [.. Enumerable.Range(0, 30).Select(i => Document(_start.AddMinutes(i), 0))];
    if (descending)
    {
      expected.Reverse();
    }

    var sources = expected.Select((doc, i) => (doc, i)).GroupBy(x => x.i % 7 % 3, x => x.doc)
      .Select(group => group.ToList().ToAsyncEnumerable()).Append(AsyncEnumerable.Empty<EventStreamDocument>()).ToList();

    (await ChronologicalOrder.MergeAsync(sources, descending).ToListAsync(TestContext.Current.CancellationToken))
      .ShouldBe(expected);
  }

  private static CosmosCrossStreamReader CreateReader(CosmosEventStoreOptions options)
  {
    CosmosClient client = new("https://localhost:1/", Convert.ToBase64String(new byte[64]));
    return new(client.GetContainer("database", "container"), options);
  }

  [Theory]
  [InlineData(false, "(root[\"Time\"] >= \"2026-10-24T11:59:59.9999999+00:00\")", "ASC")]
  [InlineData(true, "(root[\"Time\"] <= \"2026-10-25T14:00:00.0000001+00:00\")", "DESC")]
  public void OrderEvents_ShouldStartWithinOffsetRange(bool descending, string condition, string direction)
  {
    // the offset of the position must not matter
    EventStreamPosition after = new(_start.ToOffset(TimeSpan.FromHours(2)), Guid.NewGuid(), 1);

    string sql = CreateReader(new())
      .OrderEvents([Guid.NewGuid()], new() { Count = 1, Descending = descending, After = after, EventNames = ["A"] })
      .ToQueryDefinition().QueryText;

    sql.ShouldContain(condition);
    sql.ShouldContain("root[\"StreamId\"] IN (");
    sql.ShouldContain("root[\"Name\"] IN (\"A\")");
    sql.ShouldEndWith($"ORDER BY root[\"Time\"] {direction}");
  }

  [Fact]
  public void FilterStreams_ShouldTranslateMetaData()
  {
    string tenant = "T";
    string sql = CreateReader(new()).FilterStreams(null, new()
    {
      StreamFilter = m => m.TenantId == tenant && m.Additional!.ContainsKey("Region") && m.Additional["Region"] == "EU"
    }).ToQueryDefinition().QueryText;

    sql.ShouldContain("root[\"MetaData\"][\"TenantId\"] = \"T\"");
    sql.ShouldContain("IS_DEFINED(root[\"MetaData\"][\"Additional\"][\"Region\"])");
    sql.ShouldContain("root[\"MetaData\"][\"Additional\"][\"Region\"] = \"EU\"");
  }
}
