using System;
using Papst.EventStore.Testing;
using Xunit;

namespace Papst.EventStore.EntityFrameworkCore.Tests.IntegrationTests;

public class EntityFrameworkCoreCrossStreamReadTests(EntityFrameworkCoreTestFixture fixture) : CrossStreamReadTestsBase, IClassFixture<EntityFrameworkCoreTestFixture>
{
  protected override IServiceProvider BuildServiceProvider() => fixture.BuildServiceProvider();
}
