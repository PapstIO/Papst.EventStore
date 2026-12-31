#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using Papst.EventStore.Documents;
using Shouldly;
using Xunit;

namespace Papst.EventStore.Testing;

/// <summary>
/// Expected behavior of <see cref="IEventStore.ReadAsync"/> and <see cref="IEventStore.CountAsync"/>, run against every store.
/// The database can be shared with other tests, so every test uses its own event names and tenant.
/// </summary>
public abstract class CrossStreamReadTestsBase
{
  private readonly string _nameA = $"A-{Guid.NewGuid()}";
  private readonly string _nameB = $"B-{Guid.NewGuid()}";
  private readonly string _tenant = $"T-{Guid.NewGuid()}";

  protected abstract IServiceProvider BuildServiceProvider();

  protected static CancellationToken Token => TestContext.Current.CancellationToken;

  private sealed record Seed(IEventStore Store, Guid Stream1, Guid Stream2, IReadOnlyList<Guid> EventIds);

  /// <summary>
  /// Two interleaved streams: 1:A 2:A 1:B 2:B 1:A, followed by a snapshot on the first stream
  /// </summary>
  private async Task<Seed> SeedAsync()
  {
    IEventStore store = BuildServiceProvider().GetRequiredService<IEventStore>();
    Guid stream1 = Guid.NewGuid();
    Guid stream2 = Guid.NewGuid();
    await store.CreateAsync(stream1, "Entity", _tenant, "user1", null, null, new() { ["Region"] = "EU" }, Token);
    await store.CreateAsync(stream2, "Entity", _tenant, "user2", null, null, null, Token);

    List<Guid> ids = [];
    foreach ((Guid stream, string name) in new[]
      { (stream1, _nameA), (stream2, _nameA), (stream1, _nameB), (stream2, _nameB), (stream1, _nameA) })
    {
      ids.Add(await AppendAsync(store, stream, name));
    }

    await (await store.GetAsync(stream1, Token)).AppendSnapshotAsync(Guid.NewGuid(), new { Value = 1 }, cancellationToken: Token);
    return new(store, stream1, stream2, ids);
  }

  private static async Task<Guid> AppendAsync(IEventStore store, Guid streamId, string name)
  {
    // distinct times, also on stores with millisecond precision
    await Task.Delay(5, Token);
    Guid id = Guid.NewGuid();
    await (await store.GetLowLevelAsync(streamId, Token)).AppendAsync(id, name, new JObject { ["Value"] = 1 }, cancellationToken: Token);
    return id;
  }

  protected static async Task<List<EventStreamDocument>> ReadAllAsync(IEventStore store, EventStoreQuery query)
  {
    List<EventStreamDocument> documents = [];
    EventStorePage page;
    do
    {
      page = await store.ReadAsync(query, Token);
      page.Documents.Count.ShouldBeLessThanOrEqualTo(query.Count);
      documents.AddRange(page.Documents);
      query = query with { After = page.Position };
    } while (page.HasMore);

    return documents;
  }

  [Theory]
  [InlineData(1, false)]
  [InlineData(1, true)]
  [InlineData(2, false)]
  [InlineData(2, true)]
  [InlineData(5, false)]
  [InlineData(5, true)]
  [InlineData(100, false)]
  [InlineData(int.MaxValue, true)]
  public async Task ReadAsync_ShouldReturnEventsOfAllStreamsInOrder(int count, bool descending)
  {
    Seed seed = await SeedAsync();

    List<EventStreamDocument> documents = await ReadAllAsync(
      seed.Store, new() { Count = count, Descending = descending, EventNames = [_nameA, _nameB] });

    IEnumerable<Guid> expected = descending ? seed.EventIds.Reverse() : seed.EventIds;
    documents.Select(d => d.Id).ShouldBe(expected);
    documents.Select(d => d.StreamId).Distinct().Count().ShouldBe(2);
  }

  [Fact]
  public async Task ReadAsync_ShouldReturnCompleteDocument()
  {
    Seed seed = await SeedAsync();

    EventStorePage page = await seed.Store.ReadAsync(new() { Count = 1, StreamIds = [seed.Stream1] }, Token);

    EventStreamDocument document = page.Documents.ShouldHaveSingleItem();
    document.Id.ShouldBe(seed.EventIds[0]);
    document.StreamId.ShouldBe(seed.Stream1);
    document.Version.ShouldBe(0UL);
    document.Name.ShouldBe(_nameA);
    document.DocumentType.ShouldBe(EventStreamDocumentType.Event);
    document.Data["Value"]!.Value<int>().ShouldBe(1);
  }

  public static TheoryData<string, int[]> Filters => new()
  {
    { "tenant", [0, 1, 2, 3, 4] },
    { "stream", [0, 2, 4] },
    { "stream-unknown", [0, 2, 4] },
    { "unknown", [] },
    { "name", [0, 1, 4] },
    { "stream+name", [0, 4] },
    { "metadata", [1, 3] },
    { "metadata-or", [0, 1, 2, 3, 4] },
    { "additional", [0, 2, 4] },
    { "all", [2] },
    { "contradiction", [] },
    { "no-streams", [] },
    { "no-names", [] },
  };

  private EventStoreQuery CreateQuery(string filter, Seed seed)
  {
    string tenant = _tenant;
    EventStoreQuery query = new() { Count = 2 };
    return filter switch
    {
      "tenant" => query with { StreamFilter = m => m.TenantId == tenant },
      "stream" => query with { StreamIds = [seed.Stream1] },
      "stream-unknown" => query with { StreamIds = [seed.Stream1, Guid.NewGuid()] },
      "unknown" => query with { StreamIds = [Guid.NewGuid()] },
      "name" => query with { EventNames = [_nameA] },
      "stream+name" => query with { StreamIds = [seed.Stream1], EventNames = [_nameA] },
      "metadata" => query with { StreamFilter = m => m.TenantId == tenant && m.UserId == "user2" },
      "metadata-or" => query with { StreamFilter = m => m.TenantId == tenant && (m.UserId == "user1" || m.UserId == "user2") },
      "additional" => query with
      {
        StreamFilter = m => m.TenantId == tenant
          && m.Additional != null && m.Additional.ContainsKey("Region") && m.Additional["Region"] == "EU"
      },
      "all" => query with
      {
        StreamIds = [seed.Stream1, seed.Stream2], EventNames = [_nameB], StreamFilter = m => m.UserId == "user1"
      },
      "contradiction" => query with { StreamIds = [seed.Stream1], StreamFilter = m => m.UserId == "user2" },
      "no-streams" => query with { StreamIds = [] },
      "no-names" => query with { EventNames = [] },
      _ => throw new ArgumentOutOfRangeException(nameof(filter))
    };
  }

  [Theory]
  [MemberData(nameof(Filters))]
  public async Task ReadAsyncAndCountAsync_ShouldApplyFilters(string filter, int[] expected)
  {
    Seed seed = await SeedAsync();
    EventStoreQuery query = CreateQuery(filter, seed);

    List<EventStreamDocument> documents = await ReadAllAsync(seed.Store, query);
    long count = await seed.Store.CountAsync(query, Token);

    documents.Select(d => d.Id).ShouldBe(expected.Select(i => seed.EventIds[i]));
    count.ShouldBe(expected.Length);
  }

  [Fact]
  public async Task CountAsync_ShouldIgnorePage()
  {
    Seed seed = await SeedAsync();
    EventStoreQuery query = new() { Count = 2, Descending = true, EventNames = [_nameA, _nameB] };
    EventStorePage page = await seed.Store.ReadAsync(query, Token);

    long count = await seed.Store.CountAsync(query with { After = page.Position }, Token);

    count.ShouldBe(5);
  }

  [Fact]
  public async Task ReadAsyncAndCountAsync_ShouldIncludeAllStreams_WhenNotFiltered()
  {
    Seed seed = await SeedAsync();

    EventStorePage page = await seed.Store.ReadAsync(new() { Count = 10_000 }, Token);
    long count = await seed.Store.CountAsync(new(), Token);

    seed.EventIds.ShouldBeSubsetOf(page.Documents.Select(d => d.Id));
    page.Documents.ShouldAllBe(d => d.DocumentType == EventStreamDocumentType.Event);
    count.ShouldBeGreaterThanOrEqualTo(5);
  }

  [Fact]
  public async Task ReadAsync_ShouldKeepPosition_WhenPageIsEmpty()
  {
    Seed seed = await SeedAsync();
    EventStoreQuery query = new() { Count = 5, EventNames = [_nameA, _nameB] };

    EventStorePage last = await seed.Store.ReadAsync(query, Token);
    EventStorePage empty = await seed.Store.ReadAsync(query with { After = last.Position }, Token);

    last.HasMore.ShouldBeFalse();
    last.Position.ShouldBe(EventStreamPosition.Of(last.Documents[^1]));
    empty.Documents.ShouldBeEmpty();
    empty.HasMore.ShouldBeFalse();
    empty.Position.ShouldBe(last.Position);

    Guid added = await AppendAsync(seed.Store, seed.Stream2, _nameA);
    EventStorePage next = await seed.Store.ReadAsync(query with { After = empty.Position }, Token);
    next.Documents.ShouldHaveSingleItem().Id.ShouldBe(added);
  }

  [Fact]
  public async Task ReadAsync_ShouldAcceptPositionConvertedToUtc()
  {
    Seed seed = await SeedAsync();
    EventStoreQuery query = new() { Count = 2, EventNames = [_nameA, _nameB] };
    EventStreamPosition position = (await seed.Store.ReadAsync(query, Token)).Position!;

    EventStorePage page = await seed.Store.ReadAsync(
      query with { After = position with { Time = position.Time.ToUniversalTime() } }, Token);

    page.Documents.Select(d => d.Id).ShouldBe(seed.EventIds.Skip(2).Take(2));
  }

  [Fact]
  public async Task ReadAsync_ShouldUseUpdatedStreamMetaData()
  {
    Seed seed = await SeedAsync();
    string tenant = $"T-{Guid.NewGuid()}";
    IEventStream stream = await seed.Store.GetAsync(seed.Stream1, Token);
    await stream.UpdateStreamMetaData(
      new() { TenantId = tenant, UserId = "changed", Additional = new() { ["Region"] = "US" } }, Token);

    long count = await seed.Store.CountAsync(new()
    {
      StreamFilter = m => m.TenantId == tenant
        && m.Additional != null && m.Additional.ContainsKey("Region") && m.Additional["Region"] == "US"
    }, Token);

    count.ShouldBe(3);
    (await seed.Store.GetAsync(seed.Stream1, Token)).MetaData.Additional!["Region"].ShouldBe("US");
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-1)]
  public async Task ReadAsync_ShouldThrow_WhenCountIsInvalid(int count)
  {
    IEventStore store = BuildServiceProvider().GetRequiredService<IEventStore>();

    await Should.ThrowAsync<ArgumentOutOfRangeException>(() => store.ReadAsync(new() { Count = count }, Token));
  }
}
