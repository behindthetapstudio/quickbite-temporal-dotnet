using System.Collections.Concurrent;
using QuickBite.Core;

namespace QuickBite.Worker.Infrastructure;

/// <summary>
/// No-account-needed gateway for quick demos (Payments:Provider = "Fake").
/// The Track page shows a "Pay (simulated)" button that sends the PaymentReceived signal directly.
/// </summary>
public class FakePaymentGateway(ILogger<FakePaymentGateway> logger) : IPaymentGateway
{
    private readonly ConcurrentDictionary<string, decimal> refunds = new();

    public Task<string> CreateOrderAsync(string receipt, decimal amount, CancellationToken ct)
    {
        var id = $"order_fake_{receipt}";
        logger.LogInformation("PAYMENT (fake): created {GatewayOrder} for Rs {Amount}", id, amount);
        return Task.FromResult(id);
    }

    // The fake gateway can't be polled; payments only arrive through the simulated signal.
    public Task<string?> FindPaidPaymentIdAsync(string gatewayOrderId, CancellationToken ct) =>
        Task.FromResult<string?>(null);

    public Task<bool> VerifyAndCaptureAsync(string gatewayOrderId, string paymentId, decimal amount, CancellationToken ct)
    {
        logger.LogInformation("PAYMENT (fake): verified {Payment} for {GatewayOrder}", paymentId, gatewayOrderId);
        return Task.FromResult(paymentId.StartsWith("pay_sim_"));
    }

    public Task RefundAsync(string paymentId, decimal amount, string reason, CancellationToken ct)
    {
        // Idempotent: a retried refund doesn't refund twice.
        if (refunds.TryAdd(paymentId, amount))
            logger.LogInformation("PAYMENT (fake): refunded Rs {Amount} on {Payment} ({Reason})", amount, paymentId, reason);
        return Task.CompletedTask;
    }
}
