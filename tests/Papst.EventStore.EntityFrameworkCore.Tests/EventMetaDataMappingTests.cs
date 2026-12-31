using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Papst.EventStore.Documents;
using Papst.EventStore.EntityFrameworkCore.Database;
using Shouldly;
using Xunit;

namespace Papst.EventStore.EntityFrameworkCore.Tests;

/// <summary>
/// The InMemory provider does not store JSON columns, so verify here what the SQL Server provider writes and reads.
/// The commands are intercepted, a database is not required.
/// </summary>
public class EventMetaDataMappingTests
{
  [Fact]
  public async Task AppendAsync_ShouldWriteAdditional()
  {
    FakeDatabase database = new();
    await using EventStoreDbContext context = CreateContext(database);
    context.Documents.Add(new()
    {
      Id = Guid.NewGuid(),
      MetaData = new() { UserId = "user", Additional = new() { ["Region"] = "EU", ["Quote\""] = "\u00fc" } }
    });

    await context.SaveChangesAsync(TestContext.Current.CancellationToken);

    JObject metaData = JObject.Parse(database.WrittenMetaData.ShouldNotBeNull());
    metaData["UserId"]!.ToString().ShouldBe("user");
    metaData["Additional"]!.ToObject<Dictionary<string, string>>()
      .ShouldBe(new Dictionary<string, string> { ["Region"] = "EU", ["Quote\""] = "\u00fc" });
  }

  public static TheoryData<string, Dictionary<string, string>?> StoredMetaData() => new()
  {
    { """{"UserId":"user","Additional":{"Region":"EU","Empty":null}}""", new() { ["Region"] = "EU", ["Empty"] = null! } },
    // written before V7.3, when the values got lost
    { """{"Comment":null,"TenantId":null,"UserId":"user","UserName":null,"Additional":{}}""", [] },
    { """{"UserId":"user","Additional":null}""", null },
    { """{"UserId":"user"}""", null },
  };

  [Theory, MemberData(nameof(StoredMetaData))]
  public async Task Read_ShouldReturnAdditional(string stored, Dictionary<string, string>? expected)
  {
    await using EventStoreDbContext context = CreateContext(new() { StoredMetaData = stored });
    EventStreamEntity entity = new() { StreamId = Guid.NewGuid(), LatestSnapshotVersion = 0 };
    EntityFrameworkEventStream stream = new(NullLogger<EntityFrameworkEventStream>.Instance, context, entity, null!);
    EntityFrameworkEventStore store = new(NullLogger<EntityFrameworkEventStore>.Instance, NullLoggerFactory.Instance, null!, context);
    CancellationToken token = TestContext.Current.CancellationToken;

    EventStreamDocument?[] documents =
    [
      await stream.ListAsync(0, token).SingleAsync(token),
      await stream.ListDescendingAsync(0, token).SingleAsync(token),
      await stream.GetLatestSnapshot(token),
      (await store.ReadAsync(new() { Count = 10 }, token)).Documents.Single()
    ];

    foreach (EventStreamDocument? document in documents)
    {
      document.ShouldNotBeNull();
      document.MetaData.UserId.ShouldBe("user");
      document.MetaData.Additional.ShouldBe(expected);
    }
  }

  private static EventStoreDbContext CreateContext(FakeDatabase database) => new(
    new DbContextOptionsBuilder<EventStoreDbContext>()
      .UseSqlServer("Server=not-connected")
      .AddInterceptors(new FakeConnection(), database)
      .Options);

  private sealed class FakeConnection : DbConnectionInterceptor
  {
    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
      DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
      => new(InterceptionResult.Suppress());
  }

  private sealed class FakeDatabase : DbCommandInterceptor
  {
    public string? WrittenMetaData { get; private set; }
    public string StoredMetaData { get; init; } = "{}";

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
      DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
      DataTable table = new();
      if (command.CommandText.Contains("INSERT INTO [Documents] ([MetaData]", StringComparison.Ordinal))
      {
        WrittenMetaData = (string?)command.Parameters[0].Value;
      }
      else
      {
        // SQL Server returns NULL when JSON_VALUE selects an object, so the complete column has to be selected
        command.CommandText.ShouldNotContain("JSON_VALUE");
        string columns = command.CommandText[..command.CommandText.IndexOf("FROM", StringComparison.Ordinal)];
        object[] values = Regex.Matches(columns, @"\.\[(\w+)\]").Select(match => StoredValue(match.Groups[1].Value)).ToArray();
        foreach (object value in values)
        {
          table.Columns.Add(null, value.GetType());
        }
        table.Rows.Add(values);
      }

      return new(InterceptionResult<DbDataReader>.SuppressWithResult(table.CreateDataReader()));
    }

    private object StoredValue(string column) => column switch
    {
      nameof(EventStreamDocumentEntity.MetaData) => StoredMetaData,
      nameof(EventStreamDocumentEntity.Id) or nameof(EventStreamDocumentEntity.StreamId) => Guid.NewGuid(),
      nameof(EventStreamDocumentEntity.Type) => (int)EventStreamDocumentEntityType.Event,
      nameof(EventStreamDocumentEntity.Version) => 0m,
      nameof(EventStreamDocumentEntity.Time) => DateTimeOffset.Now,
      nameof(EventStreamDocumentEntity.Data) => "{}",
      _ => "Test"
    };
  }
}
