using Microsoft.Extensions.Logging;
using Temporalio.Activities;
using Temporalio.Exceptions;

namespace QuickBite.Core.Activities;

/// <summary>Menu pricing and restaurant-side side effects.</summary>
public class OrderActivities(IOrderEventPublisher events)
{
    /// <summary>Prices live outside the workflow: menus and delivery fees change without redeploys.</summary>
    [Activity]
    public Task<OrderQuote> PriceOrderAsync(string restaurantId, List<OrderLine> lines, GeoPoint deliveryLocation)
    {
        var restaurant = RestaurantDirectory.Get(restaurantId);
        decimal items = 0;
        var parts = new List<string>();
        foreach (var line in lines.Where(l => l.Quantity > 0))
        {
            var item = restaurant.Menu.FirstOrDefault(m => m.Id == line.ItemId)
                ?? throw new ApplicationFailureException($"Unknown menu item {line.ItemId}", errorType: "InvalidOrder", nonRetryable: true);
            items += item.Price * line.Quantity;
            parts.Add($"{line.Quantity} × {item.Name}");
        }

        if (parts.Count == 0)
            throw new ApplicationFailureException("Order has no items", errorType: "InvalidOrder", nonRetryable: true);

        var km = Geo.DistanceKm(restaurant.Location, deliveryLocation);
        var deliveryFee = Math.Round(20m + 8m * (decimal)km, 0);
        return Task.FromResult(new OrderQuote(items, deliveryFee, items + deliveryFee, string.Join(", ", parts)));
    }

    [Activity]
    public async Task EscalateSlowKitchenAsync(string orderId, string restaurantId)
    {
        ActivityExecutionContext.Current.Logger.LogWarning(
            "Kitchen SLA breached for {OrderId} at {Restaurant}. Calling the restaurant manager.", orderId, restaurantId);
        await events.PublishAsync(
            new OrderEvent(orderId, OrderStage.Preparing, "⚠ Support is calling the restaurant about the delay", restaurantId, null, DateTime.UtcNow),
            ActivityExecutionContext.Current.CancellationToken);
    }

    [Activity]
    public Task NotifyRestaurantCancelledAsync(string orderId, string restaurantId)
    {
        // Real app: push notification to the restaurant tablet.
        ActivityExecutionContext.Current.Logger.LogInformation(
            "Told {Restaurant} to stop preparing {OrderId}", restaurantId, orderId);
        return Task.CompletedTask;
    }
}
