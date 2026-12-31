using System;
using Papst.EventStore.Testing;
using Xunit;

namespace Papst.EventsStore.InMemory.Tests.IntegrationTests;

public class InMemoryCrossStreamReadTests(InMemoryTestFixture fixture) : CrossStreamReadTestsBase, IClassFixture<InMemoryTestFixture>
{
  protected override IServiceProvider BuildServiceProvider() => fixture.BuildServiceProvider();
}
