using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Papst.EventStore.Documents;
using Papst.EventStore.EntityFrameworkCore.Database;
using Shouldly;
using Xunit;

namespace Papst.EventStore.EntityFrameworkCore.Tests;

public class CrossStreamQueryTests
{
  private static EventStoreDbContext CreateSqlServerContext() => new(
    new DbContextOptionsBuilder<EventStoreDbContext>().UseSqlServer("Server=not-connected").Options);

  /// <summary>
  /// The integration tests use the InMemory provider, so verify here that SQL Server can execute the queries
  /// </summary>
  [Theory]
  [InlineData(false, "DESC", ">")]
  [InlineData(true, "", "<")]
  public async Task Page_ShouldTranslateToSqlServer(bool descending, string notExpected, string comparison)
  {
    await using EventStoreDbContext context = CreateSqlServerContext();
    EventStoreQuery query = new()
    {
      Count = 10,
      Descending = descending,
      StreamIds = [Guid.NewGuid(), Guid.NewGuid()],
      EventNames = ["A", "B"],
      StreamFilter = m => m.TenantId == "T" && m.UserId != null,
      After = new(DateTimeOffset.Now, Guid.NewGuid(), 3)
    };

    var documents = await CrossStreamQuery.FilterAsync(context, query, TestContext.Current.CancellationToken);
    string sql = CrossStreamQuery.Page(documents, query).Select(EntityFrameworkEventStream.Map()).ToQueryString();

    sql.ShouldContain("TOP(");
    sql.ShouldContain("[MetaDataTenantId] = N'T'");
    sql.ShouldContain($"[Time] {comparison} ");
    sql.ShouldContain($"[StreamId] {comparison} ");
    string order = sql[sql.LastIndexOf("ORDER BY", StringComparison.Ordinal)..];
    order.ShouldContain("[Time]");
    if (notExpected.Length > 0)
    {
      order.ShouldNotContain(notExpected);
    }
    else
    {
      order.Split("DESC").Length.ShouldBe(4);
    }
  }

  [Fact]
  public void Model_ShouldMatchMigrations()
  {
    using EventStoreDbContext context = CreateSqlServerContext();

    context.Database.HasPendingModelChanges().ShouldBeFalse();
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task ReadAsync_ShouldPageWithoutGaps_WhenTimesAreEqual(bool descending)
  {
    IServiceProvider services = new EntityFrameworkCoreTestFixture().BuildServiceProvider();
    EventStoreDbContext context = services.GetRequiredService<EventStoreDbContext>();
    DateTimeOffset time = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    Guid a = new("00000000-0000-0000-0000-000000000001");
    Guid b = new("00000000-0000-0000-0000-000000000002");
    EventStreamDocumentEntity[] ordered =
    [
      Document(time.AddTicks(-1).ToOffset(TimeSpan.FromHours(5)), b, 0),
      Document(time, a, 0),
      Document(time.ToOffset(TimeSpan.FromHours(2)), a, 1),
      Document(time.ToOffset(TimeSpan.FromHours(-3)), b, 1),
      Document(time.AddTicks(1).ToOffset(TimeSpan.FromHours(-5)), a, 2),
    ];
    context.Documents.AddRange(ordered);
    await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    IEventStore store = services.GetRequiredService<IEventStore>();

    List<Guid> read = [];
    EventStoreQuery query = new() { Count = 1, Descending = descending };
    EventStorePage page;
    do
    {
      page = await store.ReadAsync(query, TestContext.Current.CancellationToken);
      read.AddRange(page.Documents.Select(d => d.Id));
      query = query with { After = page.Position };
    } while (page.HasMore);

    IEnumerable<Guid> expected = ordered.Select(d => d.Id);
    read.ShouldBe(descending ? expected.Reverse() : expected);
  }

  private static EventStreamDocumentEntity Document(DateTimeOffset time, Guid streamId, ulong version) =>
    new() { Id = Guid.NewGuid(), StreamId = streamId, Version = version, Time = time, Name = "Test", Data = "{}", Type = EventStreamDocumentEntityType.Event };

  [Fact]
  public void Map_ShouldReadAdditional_WhenStoredByPreviousVersion()
  {
    EventStreamMetaData metaData = new() { TenantId = "T", Additional = new() { ["Region"] = "EU" } };

    StreamMetaDataMapper.Map(new() { MetaDataAdditionJson = JsonSerializer.Serialize(metaData) })
      .Additional.ShouldBe(metaData.Additional);
    StreamMetaDataMapper.Map(new() { MetaDataAdditionJson = JsonSerializer.Serialize(new EventStreamMetaData()) })
      .Additional.ShouldBeEmpty();
    StreamMetaDataMapper.Map(new() { MetaDataAdditionJson = StreamMetaDataMapper.SerializeAdditional(metaData.Additional) })
      .Additional.ShouldBe(metaData.Additional);
  }
}
