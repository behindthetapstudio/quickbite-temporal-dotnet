using Microsoft.Extensions.Logging;
using Temporalio.Activities;

namespace QuickBite.Core.Activities;

/// <summary>
/// Thin activity layer over the payment gateway. Retries, backoff and timeouts come from the
/// workflow's ActivityOptions. The gateway throws ApplicationFailureException(nonRetryable) for
/// 4xx "your request is wrong" errors, and ordinary exceptions for network/5xx errors (retried).
/// </summary>
public class PaymentActivities(IPaymentGateway gateway)
{
    public const string GatewayRejected = "GatewayRejected";

    [Activity]
    public Task<string> CreatePaymentOrderAsync(string orderId, decimal amount, bool simulateFlaky)
    {
        var ctx = ActivityExecutionContext.Current;

        // Demo: the first two attempts "time out", so you can watch Temporal retry in the UI.
        if (simulateFlaky && ctx.Info.Attempt < 3)
        {
            ctx.Logger.LogWarning("Payment gateway timeout (simulated) on attempt {Attempt}", ctx.Info.Attempt);
            throw new HttpRequestException("Payment gateway timed out (simulated)");
        }

        // Not idempotent at Razorpay, and that's OK: an unpaid duplicate order just expires, so no money moves.
        return gateway.CreateOrderAsync(orderId, amount, ctx.CancellationToken);
    }

    [Activity]
    public Task<string?> FindPaidPaymentAsync(string gatewayOrderId) =>
        gateway.FindPaidPaymentIdAsync(gatewayOrderId, ActivityExecutionContext.Current.CancellationToken);

    [Activity]
    public Task<bool> VerifyAndCapturePaymentAsync(string gatewayOrderId, string paymentId, decimal amount) =>
        gateway.VerifyAndCaptureAsync(gatewayOrderId, paymentId, amount, ActivityExecutionContext.Current.CancellationToken);

    [Activity]
    public Task RefundAsync(string paymentId, decimal amount, string reason) =>
        gateway.RefundAsync(paymentId, amount, reason, ActivityExecutionContext.Current.CancellationToken);
}
