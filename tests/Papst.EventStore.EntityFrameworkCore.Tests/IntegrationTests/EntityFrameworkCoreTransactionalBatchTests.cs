using Microsoft.Extensions.DependencyInjection;
using Papst.EventStore.Documents;
using Papst.EventStore.EntityFrameworkCore.Database;
using Papst.EventStore.EntityFrameworkCore.Tests.IntegrationTests.Events;
using Shouldly;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Papst.EventStore.EntityFrameworkCore.Tests.IntegrationTests;

public class EntityFrameworkCoreTransactionalBatchTests
{
  private readonly IServiceProvider _services = new EntityFrameworkCoreTestFixture().BuildServiceProvider();
  private readonly Guid _streamId = Guid.NewGuid();

  private IEventStore Store => _services.GetRequiredService<IEventStore>();

  [Fact]
  public async Task CommitAsync_ShouldAssignConsecutiveVersions()
  {
    IEventStream stream = await Store.CreateAsync(_streamId, "TestType", TestContext.Current.CancellationToken);
    Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
    await stream.AppendAsync(ids[0], new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);

    IEventStoreTransactionAppender batch = await stream.CreateTransactionalBatchAsync();
    batch
      .Add(ids[1], new TestEvent(), cancellationToken: TestContext.Current.CancellationToken)
      .Add(ids[2], new TestEvent(), new EventStreamMetaData { UserId = "user" }, TestContext.Current.CancellationToken);
    await batch.CommitAsync(TestContext.Current.CancellationToken);

    List<EventStreamDocument> events = await ReadAsync();
    events.Select(e => e.Version).ShouldBe([0UL, 1UL, 2UL]);
    events.Select(e => e.Id).ShouldBe(ids);
    events[2].MetaData.UserId.ShouldBe("user");
  }

  [Fact]
  public async Task CommitAsync_ShouldContinueStream_WhenEventsAreAppendedBeforeAndAfter()
  {
    IEventStream stream = await Store.CreateAsync(_streamId, "TestType", TestContext.Current.CancellationToken);
    Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    IEventStoreTransactionAppender batch = await stream.CreateTransactionalBatchAsync();
    batch
      .Add(ids[1], new TestEvent(), cancellationToken: TestContext.Current.CancellationToken)
      .Add(ids[2], new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);
    await stream.AppendAsync(ids[0], new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);
    await batch.CommitAsync(TestContext.Current.CancellationToken);
    stream.Version.ShouldBe(2UL);
    await stream.AppendAsync(ids[3], new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);

    List<EventStreamDocument> events = await ReadAsync();
    events.Select(e => e.Version).ShouldBe([0UL, 1UL, 2UL, 3UL]);
    events.Select(e => e.Id).ShouldBe(ids);
  }

  private async Task<List<EventStreamDocument>> ReadAsync()
  {
    _services.GetRequiredService<EventStoreDbContext>().ChangeTracker.Clear();
    IEventStream stream = await Store.GetAsync(_streamId, TestContext.Current.CancellationToken);
    return await stream.ListAsync(0, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
  }
}
