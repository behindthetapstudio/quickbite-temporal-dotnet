using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using QuickBite.Core;
using QuickBite.Core.Activities;
using Temporalio.Exceptions;

namespace QuickBite.Worker.Infrastructure;

/// <summary>
/// Real Razorpay integration (use Test Mode keys while learning).
/// Talks to the REST API directly with HttpClient so every request is visible on screen:
///   POST /v1/orders                      create the order the customer pays against
///   GET  /v1/orders/{id}/payments        reconciliation (did they pay?)
///   GET  /v1/payments/{id}               verify order id, amount, status
///   POST /v1/payments/{id}/capture       capture if the account uses manual capture
///   POST /v1/payments/{id}/refund        full or partial refund
/// Amounts are in paise (Rs 1 = 100 paise).
/// </summary>
public class RazorpayGateway(HttpClient http, ILogger<RazorpayGateway> logger) : IPaymentGateway
{
    public async Task<string> CreateOrderAsync(string receipt, decimal amount, CancellationToken ct)
    {
        var body = new
        {
            amount = ToPaise(amount),
            currency = "INR",
            receipt,                                   // our order id, max 40 chars; comes back in the order.paid webhook
            notes = new { quickbite_order_id = receipt },
        };
        var json = await SendAsync(HttpMethod.Post, "orders", body, ct);
        var id = json.GetProperty("id").GetString()!;
        logger.LogInformation("Razorpay order {GatewayOrder} created for {Receipt}, Rs {Amount}", id, receipt, amount);
        return id;
    }

    public async Task<string?> FindPaidPaymentIdAsync(string gatewayOrderId, CancellationToken ct)
    {
        var json = await SendAsync(HttpMethod.Get, $"orders/{gatewayOrderId}/payments", null, ct);
        foreach (var p in json.GetProperty("items").EnumerateArray())
        {
            var status = p.GetProperty("status").GetString();
            if (status is "captured" or "authorized") return p.GetProperty("id").GetString();
        }
        return null;
    }

    public async Task<bool> VerifyAndCaptureAsync(string gatewayOrderId, string paymentId, decimal amount, CancellationToken ct)
    {
        var p = await SendAsync(HttpMethod.Get, $"payments/{paymentId}", null, ct);

        var orderId = p.TryGetProperty("order_id", out var o) ? o.GetString() : null;
        var paidPaise = p.GetProperty("amount").GetInt64();
        if (orderId != gatewayOrderId || paidPaise != ToPaise(amount))
        {
            logger.LogWarning("Payment {Payment} does not match order {GatewayOrder} / amount {Amount}", paymentId, gatewayOrderId, amount);
            return false;
        }

        switch (p.GetProperty("status").GetString())
        {
            case "captured":
                return true;
            case "authorized":
                // Account is on manual capture: money is only reserved. Capture it now.
                await SendAsync(HttpMethod.Post, $"payments/{paymentId}/capture",
                    new { amount = paidPaise, currency = "INR" }, ct);
                logger.LogInformation("Captured {Payment}", paymentId);
                return true;
            default:
                return false; // "created" or "failed"
        }
    }

    public async Task RefundAsync(string paymentId, decimal amount, string reason, CancellationToken ct)
    {
        // Idempotency: if an earlier attempt already refunded (and only the response was lost), don't refund twice.
        var p = await SendAsync(HttpMethod.Get, $"payments/{paymentId}", null, ct);
        var alreadyRefunded = p.GetProperty("amount_refunded").GetInt64();
        var target = ToPaise(amount);
        if (alreadyRefunded >= target)
        {
            logger.LogInformation("Refund for {Payment} already done ({Paise} paise). Skipping.", paymentId, alreadyRefunded);
            return;
        }

        var json = await SendAsync(HttpMethod.Post, $"payments/{paymentId}/refund",
            new { amount = target - alreadyRefunded, notes = new { reason } }, ct);
        logger.LogInformation("Refund {Refund} of Rs {Amount} issued on {Payment}",
            json.GetProperty("id").GetString(), (target - alreadyRefunded) / 100m, paymentId);
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);

        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);

        if (response.IsSuccessStatusCode)
            return JsonDocument.Parse(text).RootElement.Clone();

        // 4xx (except 429 rate limit) = our request is wrong: retrying won't fix it.
        if ((int)response.StatusCode is >= 400 and < 500 && response.StatusCode != HttpStatusCode.TooManyRequests)
        {
            throw new ApplicationFailureException(
                $"Razorpay {(int)response.StatusCode}: {text}", errorType: PaymentActivities.GatewayRejected, nonRetryable: true);
        }

        // 5xx / 429 = their problem or temporary: throw normally so Temporal retries with backoff.
        throw new HttpRequestException($"Razorpay {(int)response.StatusCode}: {text}");
    }

    private static long ToPaise(decimal rupees) => (long)Math.Round(rupees * 100m, MidpointRounding.AwayFromZero);
}
