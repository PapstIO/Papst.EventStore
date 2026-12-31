using System;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using Papst.EventStore.Documents;
using Shouldly;
using Xunit;

namespace Papst.EventStore.Tests;

public class EventStorePageTests
{
  private static readonly DateTimeOffset _time = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

  private static EventStreamDocument Document(DateTimeOffset time, Guid streamId, ulong version) =>
    new() { Id = Guid.NewGuid(), StreamId = streamId, Version = version, Time = time };

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void CreateFromUnordered_ShouldPageWithoutGaps_WhenTimesAreEqual(bool descending)
  {
    Guid a = new("00000000-0000-0000-0000-000000000001");
    Guid b = new("00000000-0000-0000-0000-000000000002");
    // same instant in different offsets
    EventStreamDocument[] ordered =
    [
      Document(_time.AddTicks(-1).ToOffset(TimeSpan.FromHours(5)), b, 0),
      Document(_time, a, 0),
      Document(_time.ToOffset(TimeSpan.FromHours(2)), a, 1),
      Document(_time.ToOffset(TimeSpan.FromHours(-3)), b, 1),
      Document(_time.AddTicks(1).ToOffset(TimeSpan.FromHours(-5)), a, 2),
    ];
    EventStoreQuery query = new() { Count = 1, Descending = descending };

    var read = Enumerable.Range(0, ordered.Length).Select(_ =>
    {
      EventStorePage page = EventStorePage.CreateFromUnordered(ordered.OrderBy(d => d.Id), query);
      query = query with { After = page.Position };
      return page;
    }).ToList();

    read.Select(p => p.Documents.Single()).ShouldBe(descending ? ordered.Reverse() : ordered);
    read.Select(p => p.HasMore).ShouldBe([true, true, true, true, false]);
  }

  [Fact]
  public void Create_ShouldTrimAdditionalDocument()
  {
    var documents = Enumerable.Range(0, 3).Select(i => Document(_time, Guid.Empty, (ulong)i)).ToList();

    EventStorePage page = EventStorePage.Create(documents, new() { Count = 2 });

    page.Documents.ShouldBe(documents.Take(2));
    page.HasMore.ShouldBeTrue();
    page.Position.ShouldBe(new(_time, Guid.Empty, 1));
  }

  [Fact]
  public async Task ReadAsyncAndCountAsync_ShouldThrow_WhenStoreDoesNotImplementThem()
  {
    IEventStore store = new Mock<IEventStore> { CallBase = true }.Object;

    await Should.ThrowAsync<NotSupportedException>(() => store.ReadAsync(new() { Count = 1 }));
    await Should.ThrowAsync<NotSupportedException>(() => store.CountAsync(new()));
  }
}
