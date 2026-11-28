namespace QuickBite.Core;

// Activities depend on these interfaces; the Worker supplies the implementations.
// The payment gateway is swappable by config: "Fake" (no account needed) or "Razorpay" (real test mode).

public interface IRiderRegistry
{
    Task<RiderInfo?> FindNearestAvailableAsync(GeoPoint near, IReadOnlyCollection<string> exclude);
    Task<bool> TryReserveAsync(string riderId, string orderId);
    Task ReleaseAsync(string riderId, string orderId);
}

public interface IPaymentGateway
{
    /// <summary>Creates a gateway-side order (Razorpay "order_xxx") the customer will pay against.</summary>
    Task<string> CreateOrderAsync(string receipt, decimal amount, CancellationToken ct);

    /// <summary>Reconciliation: asks the gateway directly whether this order has been paid. Returns the payment id or null.</summary>
    Task<string?> FindPaidPaymentIdAsync(string gatewayOrderId, CancellationToken ct);

    /// <summary>Never trust the browser: confirm the payment belongs to this order and amount, and capture it if needed.</summary>
    Task<bool> VerifyAndCaptureAsync(string gatewayOrderId, string paymentId, decimal amount, CancellationToken ct);

    /// <summary>Refunds up to <paramref name="amount"/> in total. Safe to call again (idempotent).</summary>
    Task RefundAsync(string paymentId, decimal amount, string reason, CancellationToken ct);
}

public interface IOrderEventPublisher
{
    Task PublishAsync(OrderEvent orderEvent, CancellationToken ct);
}
