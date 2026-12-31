# Azure Cosmos Implementation of Event Stream

The Azure Cosmos Implementation needs to be added to the dependency injection container.

To achieve this, there are two extension methods available, one using a client factory function and one a direct `CosmosClient` parameter:
```csharp
IServiceCollection services;

// direct CosmosClient parameter
services.AddCosmosEventStore(
    new CosmosClient(...),
    "database",
    "container");

// CosmosClient Factory, that has a IServiceProvider as parameter
services.AddCosmosEventStore(
    sp => sp.GetRequiredService<CosmosClient>(),
    "database",
    "container");
```

In addition it is necessary to Configure the class `CosmosEventStoreOptions` with the options below.

## Configuration

The CosmosEventStore class uses the [Options pattern](https://docs.microsoft.com/en-us/aspnet/core/fundamentals/configuration/options?view=aspnetcore-3.1) to retrieve its configuration.
Therefore, the Configuration must be added to the Dependency Injection by using `services.Configure<CosmosEventStoreOptions>()`.
The C# representation of the Configuration Sections looks like this:

```csharp
public class CosmosEventStoreOptions
{
  /// <summary>
  /// Count of retries when two parties are updating the same stream to avoid concurrency issues
  /// </summary>
  public int ConcurrencyRetryCount { get; set; } = 3;
  
  /// <summary>
  /// Whether to try to build the index for an existing stream, when no index is found
  /// or to return a <see cref="Papst.EventStore.Exceptions.EventStreamNotFoundException"/>
  /// </summary>
  public bool BuildIndexOnNotFound { get; set; }
  
  /// <summary>
  /// Flag if the Tenant Id of the Stream Meta Data should be updated when appending a new event
  /// </summary>
  public bool UpdateTenantIdOnAppend { get; set; } = true;

  /// <summary>
  /// Smallest UTC offset the Time of any stored event has been written with
  /// </summary>
  public TimeSpan MinTimeOffset { get; set; } = TimeSpan.FromHours(-12);

  /// <summary>
  /// Largest UTC offset the Time of any stored event has been written with
  /// </summary>
  public TimeSpan MaxTimeOffset { get; set; } = TimeSpan.FromHours(14);
}
```

## Reading Events over multiple Streams

`ReadAsync` and `CountAsync` query all partitions, unless they are limited by `StreamIds` or `StreamFilter`. Counting has to
cover every matching event, so its cost grows with the store: count once, not for every page.

### Time zones of the writers

The time of an event is stored as text with the UTC offset of its writer, so Cosmos DB orders events by local time. The store
restores the chronological order, for which it has to read events beyond the requested page: by default those of up to 26
hours, the difference between the most distant time zones.

Set `MinTimeOffset` and `MaxTimeOffset` to the offsets of your writers to reduce this:

| Writers | `MinTimeOffset` | `MaxTimeOffset` |
|---|---|---|
| Only UTC, e.g. the default of Azure | `0` | `0` |
| Central Europe, including daylight saving time | `1h` | `2h` |

The range must cover **all** stored events, including those written by developer machines. Events outside of it can be returned
in the wrong order or be skipped.

### Requirements

* The indexing policy has to include `/Time/?`, which the default policy does.
* Streams without an index document (see [Migration](#migration)) do not have metadata, so a `StreamFilter` never matches them.

## Deleting an Event Stream

`DeleteAsync` removes an entire stream from the Cosmos container. Because every document of a stream (the index document as well as all event and snapshot documents) shares the same `/StreamId` partition key, deletion enumerates all documents in that partition and deletes each of them:

```csharp
await eventStore.DeleteAsync(streamId);
```

The stream's existence is verified first by reading its index document; if it is not found, an `EventStreamNotFoundException` is thrown. The action is logged at `Information` level.

## Migration

With the new V5 based implementation, there is need for an index document in the cosmos database for each stream.

For a convenient upgrade, there has been an option to the configuration added, that builds an index, when a stream is requested using `GetAsync` method in `IEventStore` and the stream is not found.

A manual upgrade is not yet supported.