using System.Net;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Papst.EventStore.Aggregation.EventRegistration;
using Testcontainers.CosmosDb;
using Xunit;

namespace Papst.EventStore.AzureCosmos.Tests;

/// <summary>
/// All integration tests share one emulator. Starting one for every test class overloads the build agents.
/// </summary>
[CollectionDefinition(Name)]
public class CosmosDbCollection : ICollectionFixture<CosmosDbIntegrationTestFixture>
{
  public const string Name = "CosmosDb";
}

public class CosmosDbIntegrationTestFixture : IAsyncLifetime
{
  public string DatabaseName => CosmosDatabaseName;
  public string ContainerName => CosmosContainerId;

  private const ushort InternalPort = 8081;
  //private const string CosmosEmulatorImage = "mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-preview-testcontainers";
  private const string CosmosEmulatorImage = "mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-EN20260430pre";

  private readonly CosmosDbContainer _cosmosDbContainer =
    new CosmosDbBuilder(CosmosEmulatorImage)
      .WithPortBinding(InternalPort, true)
      .WithEnvironment("AZURE_COSMOS_EMULATOR_ENABLE_DATA_PERSISTANCE", "false")
      .WithAutoRemove(true)
      .Build();
  private CosmosClient? _cosmosClient;

  public const string CosmosContainerId = "Events";

  public const string CosmosDatabaseName = "EventStore";

  public async ValueTask InitializeAsync()
  {

    await _cosmosDbContainer.StartAsync();

    _cosmosClient = new CosmosClient(_cosmosDbContainer.GetConnectionString(), new CosmosClientOptions
    {
      HttpClientFactory = () => _cosmosDbContainer.HttpClient,
      ConnectionMode = Microsoft.Azure.Cosmos.ConnectionMode.Gateway
    });

    await WhenReadyAsync(async () =>
    {
      var database = await _cosmosClient.CreateDatabaseIfNotExistsAsync(DatabaseName);
      await database.Database.CreateContainerIfNotExistsAsync(ContainerName, "/StreamId");
    });
  }

  /// <summary>
  /// The emulator already accepts requests while its database is still starting, and answers them with 503 until it is ready
  /// </summary>
  private static async Task WhenReadyAsync(Func<Task> action)
  {
    using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
    while (true)
    {
      try
      {
        await action();
        return;
      }
      catch (CosmosException e) when (e.StatusCode == HttpStatusCode.ServiceUnavailable && !timeout.IsCancellationRequested)
      {
        await Task.Delay(TimeSpan.FromSeconds(1));
      }
    }
  }

  public IServiceProvider BuildServiceProvider(Action<IServiceCollection>? configureServices = null)
  {
    if (_cosmosClient == null)
    {
      throw new NotSupportedException();
    }

    var services = new ServiceCollection();
    services.AddLogging();

    services.AddCosmosEventStore(_cosmosClient, CosmosDatabaseName, CosmosContainerId);
    services.AddCodeGeneratedEvents();
    services.AddRegisteredEventAggregation();
    services.AddSingleton(_cosmosClient);

    configureServices?.Invoke(services);

    return services.BuildServiceProvider();
  }

  public async ValueTask DisposeAsync()
  {
    _cosmosClient?.Dispose();

    await _cosmosDbContainer.StopAsync();
    await _cosmosDbContainer.DisposeAsync();
  }

  private sealed class WaitUntil : IWaitUntil
  {
    private readonly HttpClient _client;

    public WaitUntil()
    {
      var handler = new HttpClientHandler();
      handler.ClientCertificateOptions = ClientCertificateOption.Manual;
      handler.ServerCertificateCustomValidationCallback =
          (httpRequestMessage, cert, cetChain, policyErrors) =>
          {
            return true;
          };
      _client = new HttpClient(handler);
    }
    public async Task<bool> UntilAsync(IContainer container)
    {
      // CosmosDB's preconfigured HTTP client will redirect the request to the container.

      bool foundPort = container.GetMappedPublicPorts().TryGetValue(InternalPort, out ushort port);

      string requestUri = "https://localhost" + (foundPort ? $":{port}" : "");
      //var httpClient = ((CosmosDbContainer)container).HttpClient;

      try
      {
        using var httpResponse = await _client.GetAsync(requestUri).ConfigureAwait(false);

        return httpResponse.IsSuccessStatusCode;
      }
      catch (Exception)
      {
        return false;
      }
      finally
      {
        //httpClient.Dispose();
      }
    }
  }
}
