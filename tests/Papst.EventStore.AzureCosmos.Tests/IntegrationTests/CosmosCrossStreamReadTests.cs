using System;
using Papst.EventStore.Testing;
using Xunit;

namespace Papst.EventStore.AzureCosmos.Tests.IntegrationTests;

public class CosmosCrossStreamReadTests(CosmosDbIntegrationTestFixture fixture) : CrossStreamReadTestsBase, IClassFixture<CosmosDbIntegrationTestFixture>
{
  protected override IServiceProvider BuildServiceProvider() => fixture.BuildServiceProvider();
}
