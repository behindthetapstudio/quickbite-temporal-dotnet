using QuickBite.Core;

namespace QuickBite.Web.Services;

/// <summary>
/// In-process pub/sub. Interactive Server components subscribe; Blazor's SignalR circuit
/// carries the re-render to the browser, so no extra JS or SignalR client is needed.
/// </summary>
public class LiveEventBus
{
    public event Action<OrderEvent>? EventReceived;

    public void Publish(OrderEvent orderEvent) => EventReceived?.Invoke(orderEvent);
}
