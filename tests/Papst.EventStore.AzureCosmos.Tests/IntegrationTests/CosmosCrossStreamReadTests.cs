using System;
using Papst.EventStore.Testing;
using Xunit;

namespace Papst.EventStore.AzureCosmos.Tests.IntegrationTests;

[Collection(CosmosDbCollection.Name)]
public class CosmosCrossStreamReadTests(CosmosDbIntegrationTestFixture fixture) : CrossStreamReadTestsBase
{
  protected override IServiceProvider BuildServiceProvider() => fixture.BuildServiceProvider();
}
