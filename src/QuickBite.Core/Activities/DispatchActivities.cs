using Temporalio.Activities;

namespace QuickBite.Core.Activities;

/// <summary>
/// Activities = side-effecting work (DB, HTTP, SMS). Temporal retries them for us,
/// so they must be safe to run more than once (idempotent).
/// </summary>
public class DispatchActivities(IRiderRegistry riders, IOrderEventPublisher events)
{
    [Activity]
    public Task<RiderInfo?> FindNearestRiderAsync(GeoPoint near, List<string> exclude) =>
        riders.FindNearestAvailableAsync(near, exclude);

    [Activity]
    public Task<bool> ReserveRiderAsync(string riderId, string orderId) =>
        riders.TryReserveAsync(riderId, orderId);

    [Activity]
    public Task ReleaseRiderAsync(string riderId, string orderId) =>
        riders.ReleaseAsync(riderId, orderId);

    [Activity]
    public Task PublishOrderEventAsync(OrderEvent orderEvent) =>
        events.PublishAsync(orderEvent, ActivityExecutionContext.Current.CancellationToken);
}
