using Microsoft.Extensions.DependencyInjection;
using Papst.EventStore.Documents;
using Papst.EventStore.Exceptions;
using Papst.EventStore.FileSystem.Tests.IntegrationTests.Events;
using Shouldly;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Papst.EventStore.FileSystem.Tests.IntegrationTests;

public class FileSystemEventStreamTests : IClassFixture<FileSystemTestFixture>
{
  private static readonly EventStreamMetaData _metaData = new()
  {
    UserId = "user",
    UserName = "name",
    TenantId = "tenant",
    Comment = "comment",
    Additional = new() { ["Region"] = "EU" }
  };

  private readonly FileSystemTestFixture _fixture;
  private readonly IEventStore _store;
  private readonly Guid _streamId = Guid.NewGuid();

  public FileSystemEventStreamTests(FileSystemTestFixture fixture)
  {
    _fixture = fixture;
    _store = fixture.BuildServiceProvider().GetRequiredService<IEventStore>();
  }

  [Fact]
  public async Task AppendAsync_ShouldStoreMetaData()
  {
    IEventStream stream = await CreateAsync();

    await stream.AppendAsync(Guid.NewGuid(), new TestEvent(), _metaData, TestContext.Current.CancellationToken);

    ShouldMatchMetaData((await ReadAsync()).ShouldHaveSingleItem().MetaData);
  }

  [Fact]
  public async Task CommitAsync_ShouldStoreEventsWithMetaData()
  {
    IEventStream stream = await CreateAsync();
    Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];

    IEventStoreTransactionAppender batch = await stream.CreateTransactionalBatchAsync();
    batch
      .Add(ids[0], new TestEvent(), _metaData, TestContext.Current.CancellationToken)
      .Add(ids[1], new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);
    await batch.CommitAsync(TestContext.Current.CancellationToken);

    List<EventStreamDocument> events = await ReadAsync();
    events.Select(e => e.Id).ShouldBe(ids);
    events.Select(e => e.Version).ShouldBe([0UL, 1UL]);
    ShouldMatchMetaData(events[0].MetaData);
    events[1].MetaData.ShouldBe(new EventStreamMetaData());
  }

  [Fact]
  public async Task CommitAsync_ShouldThrow_WhenCancelled()
  {
    IEventStream stream = await CreateAsync();
    IEventStoreTransactionAppender batch = await stream.CreateTransactionalBatchAsync();
    batch.Add(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);

    await Should.ThrowAsync<OperationCanceledException>(() => batch.CommitAsync(new CancellationToken(true)));

    // the batch has not left anything behind, so it can be repeated
    await batch.CommitAsync(TestContext.Current.CancellationToken);
    (await ReadAsync()).ShouldHaveSingleItem().Version.ShouldBe(0UL);
  }

  [Fact]
  public async Task CommitAsync_ShouldThrowAndStoreNothing_WhenVersionExists()
  {
    // two instances of the same stream: the second one does not know the event appended by the first one
    IEventStream stream = await CreateAsync();
    IEventStream outdated = await _store.GetAsync(_streamId, TestContext.Current.CancellationToken);
    await stream.AppendAsync(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);
    IEventStoreTransactionAppender batch = await outdated.CreateTransactionalBatchAsync();
    batch
      .Add(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken)
      .Add(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);

    await Should.ThrowAsync<EventStreamVersionMismatchException>(() => batch.CommitAsync(TestContext.Current.CancellationToken));

    (await ReadAsync()).ShouldHaveSingleItem();
    await stream.AppendAsync(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);
    (await ReadAsync()).Select(e => e.Version).ShouldBe([0UL, 1UL]);
  }

  [Fact]
  public async Task CommitAsync_ShouldRemoveWrittenEvents_WhenLaterEventFails()
  {
    // version 1 exists, while the stream continues with version 0
    IEventStream stream = await CreateAsync();
    IEventStream outdated = await _store.GetAsync(_streamId, TestContext.Current.CancellationToken);
    await stream.AppendAsync(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);
    await stream.AppendAsync(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);
    string first = Path.Combine(_fixture.StreamPath(_streamId), "0000000000", "000000000000.json");
    File.Delete(first);
    IEventStoreTransactionAppender batch = await outdated.CreateTransactionalBatchAsync();
    batch
      .Add(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken)
      .Add(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);

    await Should.ThrowAsync<EventStreamVersionMismatchException>(() => batch.CommitAsync(TestContext.Current.CancellationToken));

    File.Exists(first).ShouldBeFalse();
    outdated.Version.ShouldBe(0UL);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(100)]
  public async Task GetLatestSnapshot_ShouldReturnSnapshot(int eventsBefore)
  {
    IEventStream stream = await CreateAsync();
    for (int i = 0; i < eventsBefore; i++)
    {
      await stream.AppendAsync(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);
    }
    Guid snapshotId = Guid.NewGuid();
    await stream.AppendSnapshotAsync(snapshotId, new TestEvent { Test = "snapshot" }, _metaData, TestContext.Current.CancellationToken);
    await stream.AppendAsync(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);

    stream = await _store.GetAsync(_streamId, TestContext.Current.CancellationToken);
    EventStreamDocument? snapshot = await stream.GetLatestSnapshot(TestContext.Current.CancellationToken);

    snapshot.ShouldNotBeNull();
    snapshot.Id.ShouldBe(snapshotId);
    snapshot.Version.ShouldBe((ulong)eventsBefore);
    snapshot.DocumentType.ShouldBe(EventStreamDocumentType.Snapshot);
    snapshot.Data["Test"]!.ToString().ShouldBe("snapshot");
    ShouldMatchMetaData(snapshot.MetaData);
  }

  [Theory]
  [InlineData(3ul, 2ul, new[] { 3ul, 2ul })]
  [InlineData(2ul, 2ul, new[] { 2ul })]
  [InlineData(1ul, 0ul, new[] { 1ul, 0ul })]
  [InlineData(1ul, 2ul, new ulong[0])]
  public async Task ListDescendingAsync_ShouldStopAtStartVersion(ulong endVersion, ulong startVersion, ulong[] expected)
  {
    IEventStream stream = await CreateAsync();
    for (int i = 0; i < 4; i++)
    {
      await stream.AppendAsync(Guid.NewGuid(), new TestEvent(), cancellationToken: TestContext.Current.CancellationToken);
    }

    List<EventStreamDocument> events = await stream
      .ListDescendingAsync(endVersion, startVersion, TestContext.Current.CancellationToken)
      .ToListAsync(TestContext.Current.CancellationToken);

    events.Select(e => e.Version).ShouldBe(expected);
  }

  private Task<IEventStream> CreateAsync() => _store.CreateAsync(_streamId, "TestType", TestContext.Current.CancellationToken);

  private async Task<List<EventStreamDocument>> ReadAsync()
  {
    IEventStream stream = await _store.GetAsync(_streamId, TestContext.Current.CancellationToken);
    return await stream.ListAsync(0, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
  }

  private static void ShouldMatchMetaData(EventStreamMetaData actual)
  {
    (actual with { Additional = null }).ShouldBe(_metaData with { Additional = null });
    actual.Additional.ShouldBe(_metaData.Additional);
  }
}
