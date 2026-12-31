using Microsoft.Extensions.DependencyInjection;
using Papst.EventStore;
using Papst.EventStore.Documents;
using Papst.EventStore.InMemory;
using SampleCrossStreamRead;

// Shows a timeline over the events of multiple streams.
// The in-memory store is used here, the API is the same for every other store.
ServiceProvider services = new ServiceCollection()
  .AddLogging()
  .AddInMemoryEventStore()
  .AddCodeGeneratedEvents()
  .BuildServiceProvider();
IEventStore store = services.GetRequiredService<IEventStore>();

Guid order1 = await CreateStreamAsync("Order", tenantId: "contoso", region: "EU");
Guid order2 = await CreateStreamAsync("Order", tenantId: "contoso", region: "US");
Guid chat = await CreateStreamAsync("Chat", tenantId: "contoso", region: "EU");
Guid otherTenant = await CreateStreamAsync("Order", tenantId: "fabrikam", region: "EU");

await AppendAsync(order1, new OrderPlaced("Keyboard"));
await AppendAsync(chat, new MessageSent("When will my order arrive?"));
await AppendAsync(order2, new OrderPlaced("Monitor"));
await AppendAsync(otherTenant, new OrderPlaced("Mouse"));
await AppendAsync(order1, new OrderShipped("DHL"));
await AppendAsync(order2, new OrderShipped("UPS"));

// All filters are optional. Without any of them, the events of all streams are returned.
await PrintTimelineAsync("All events, oldest first", new() { Count = 4 });

await PrintTimelineAsync("Everything of tenant contoso, newest first", new()
{
  Count = 2,
  Descending = true,
  StreamFilter = metaData => metaData.TenantId == "contoso"
});

await PrintTimelineAsync("One order together with its chat", new() { Count = 10, StreamIds = [order1, chat] });

// not every stream has to have the additional value, so check that it exists before comparing it
await PrintTimelineAsync("Orders placed in the EU", new()
{
  Count = 10,
  EventNames = ["OrderPlaced"],
  StreamFilter = metaData => metaData.Additional != null
    && metaData.Additional.ContainsKey("Region")
    && metaData.Additional["Region"] == "EU"
});

async Task PrintTimelineAsync(string title, EventStoreQuery query)
{
  // counts all matching events, not only those of the first page
  long total = await store.CountAsync(query);
  Console.WriteLine($"--- {title} ({total} events) ---");

  int pageNumber = 1;
  EventStorePage page;
  do
  {
    page = await store.ReadAsync(query);
    Console.WriteLine($"Page {pageNumber++}");
    foreach (EventStreamDocument document in page.Documents)
    {
      Console.WriteLine($"  {document.Time:HH:mm:ss.fff}  {document.TargetType,-5}  {document.Name,-12}  "
        + document.Data.ToString(Newtonsoft.Json.Formatting.None));
    }

    // continue after the last event of this page
    query = query with { After = page.Position };
  } while (page.HasMore);

  Console.WriteLine();
}

async Task<Guid> CreateStreamAsync(string targetType, string tenantId, string region)
{
  Guid streamId = Guid.NewGuid();
  await store.CreateAsync(streamId, targetType, tenantId, userId: null, username: null, comment: null,
    additionalMetaData: new() { ["Region"] = region });
  return streamId;
}

async Task AppendAsync<TEvent>(Guid streamId, TEvent evt) where TEvent : notnull
{
  IEventStream stream = await store.GetAsync(streamId);
  await stream.AppendAsync(Guid.NewGuid(), evt);
  await Task.Delay(10); // makes the times in the output distinguishable
}
