using System;
using Papst.EventStore.Testing;
using Xunit;

namespace Papst.EventStore.MongoDB.Tests.IntegrationTests;

public class MongoDBCrossStreamReadTests(MongoDBIntegrationTestFixture fixture) : CrossStreamReadTestsBase, IClassFixture<MongoDBIntegrationTestFixture>
{
  protected override IServiceProvider BuildServiceProvider() => fixture.BuildServiceProvider();
}
