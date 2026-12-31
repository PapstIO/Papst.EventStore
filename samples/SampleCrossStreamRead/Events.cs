using Papst.EventStore.Aggregation.EventRegistration;

namespace SampleCrossStreamRead;

[EventName("OrderPlaced")]
public record OrderPlaced(string Product);

[EventName("OrderShipped")]
public record OrderShipped(string Carrier);

[EventName("MessageSent")]
public record MessageSent(string Text);
