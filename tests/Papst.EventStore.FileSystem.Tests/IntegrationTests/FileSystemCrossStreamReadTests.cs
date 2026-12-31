using System;
using Papst.EventStore.Testing;
using Xunit;

namespace Papst.EventStore.FileSystem.Tests.IntegrationTests;

public class FileSystemCrossStreamReadTests(FileSystemTestFixture fixture) : CrossStreamReadTestsBase, IClassFixture<FileSystemTestFixture>
{
  protected override IServiceProvider BuildServiceProvider() => fixture.BuildServiceProvider();
}
