using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Papst.EventStore.AzureCosmos.Tests.IntegrationTests.Models;
using Shouldly;
using Xunit;

namespace Papst.EventStore.AzureCosmos.Tests.IntegrationTests;

public class CosmosTimeZoneReadTests(CosmosDbIntegrationTestFixture fixture) : IClassFixture<CosmosDbIntegrationTestFixture>
{
  private static CancellationToken Token => TestContext.Current.CancellationToken;

  /// <summary>
  /// A writer in a given time zone
  /// </summary>
  private sealed class WriterClock(DateTimeOffset now, TimeSpan offset) : TimeProvider
  {
    public override DateTimeOffset GetUtcNow() => now;
    public override TimeZoneInfo LocalTimeZone { get; } =
      TimeZoneInfo.CreateCustomTimeZone($"Test{offset}", offset, null, null);
  }

  private IEventStore CreateStore(TimeProvider clock) => fixture
    .BuildServiceProvider(services => services.Replace(ServiceDescriptor.Singleton(clock)))
    .GetRequiredService<IEventStore>();

  [Theory]
  [InlineData(false, 1)]
  [InlineData(true, 1)]
  [InlineData(false, 3)]
  [InlineData(true, 3)]
  public async Task ReadAsync_ShouldOrderByInstant_WhenWritersUseDifferentTimeZones(bool descending, int count)
  {
    // arrange: two events for every instant, so that times are equal as well
    int[] offsets = [14, -12, 2, 0, -5, 1, 14, -12];
    DateTimeOffset start = new(2026, 10, 25, 0, 0, 0, TimeSpan.Zero);
    Guid[] streamIds = [Guid.NewGuid(), Guid.NewGuid()];
    foreach (Guid streamId in streamIds)
    {
      await CreateStore(TimeProvider.System).CreateAsync(streamId, nameof(TestEntity), Token);
    }

    for (int i = 0; i < offsets.Length; i++)
    {
      IEventStore writer = CreateStore(new WriterClock(start.AddMinutes(i / 2 * 30), TimeSpan.FromHours(offsets[i])));
      await (await writer.GetAsync(streamIds[i % 2], Token)).AppendAsync(Guid.NewGuid(), new TestAppendedEvent(), cancellationToken: Token);
    }

    // act
    IEventStore store = CreateStore(TimeProvider.System);
    EventStoreQuery query = new() { Count = count, Descending = descending, StreamIds = streamIds };
    List<EventStreamPosition> read = [];
    EventStorePage page;
    do
    {
      page = await store.ReadAsync(query, Token);
      read.AddRange(page.Documents.Select(EventStreamPosition.Of));
      query = query with { After = page.Position };
    } while (page.HasMore);

    // assert
    read.Count.ShouldBe(offsets.Length);
    read.Distinct().Count().ShouldBe(offsets.Length);
    read.ShouldBe(descending ? read.OrderDescending() : read.Order());
  }

  [Fact]
  public async Task ReadAsyncAndCountAsync_ShouldCombineQueries_WhenManyStreamsAreRequested()
  {
    IEventStore store = CreateStore(TimeProvider.System);
    Guid[] streamIds = [Guid.NewGuid(), Guid.NewGuid()];
    foreach (Guid streamId in streamIds)
    {
      await store.CreateAsync(streamId, nameof(TestEntity), Token);
    }

    for (int i = 0; i < 6; i++)
    {
      await (await store.GetAsync(streamIds[i % 2], Token)).AppendAsync(Guid.NewGuid(), new TestAppendedEvent(), cancellationToken: Token);
    }

    // the unknown ids place the two streams into different queries
    EventStoreQuery query = new()
    {
      Count = 10,
      StreamIds =
      [
        streamIds[0],
        .. Enumerable.Range(0, CosmosCrossStreamReader.MaxStreamIdsPerQuery).Select(_ => Guid.NewGuid()),
        streamIds[1]
      ]
    };

    EventStorePage page = await store.ReadAsync(query, Token);

    page.Documents.Select(d => d.StreamId).ShouldBe(Enumerable.Range(0, 6).Select(i => streamIds[i % 2]));
    (await store.CountAsync(query, Token)).ShouldBe(6);
  }
}
