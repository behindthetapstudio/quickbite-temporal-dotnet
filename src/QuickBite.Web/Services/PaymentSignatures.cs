using System.Security.Cryptography;
using System.Text;

namespace QuickBite.Web.Services;

/// <summary>
/// The two Razorpay signatures, both HMAC-SHA256 (hex):
///  1. Checkout signature: HMAC(key = API key secret, message = "{order_id}|{payment_id}")
///     proves the browser didn't invent a payment id.
///  2. Webhook signature (X-Razorpay-Signature header): HMAC(key = webhook secret, message = raw request body)
///     proves the webhook really came from Razorpay.
/// Written by hand (no SDK) so viewers can see there's no magic.
/// </summary>
public static class PaymentSignatures
{
    public static bool VerifyCheckout(string gatewayOrderId, string paymentId, string signature, string keySecret) =>
        Matches(Hmac(keySecret, $"{gatewayOrderId}|{paymentId}"), signature);

    public static bool VerifyWebhook(string rawBody, string signature, string webhookSecret) =>
        Matches(Hmac(webhookSecret, rawBody), signature);

    private static byte[] Hmac(string secret, string message) =>
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(message));

    private static bool Matches(byte[] expected, string signatureHex)
    {
        if (string.IsNullOrWhiteSpace(signatureHex)) return false;
        byte[] given;
        try { given = Convert.FromHexString(signatureHex); }
        catch (FormatException) { return false; }
        // Constant-time comparison: don't leak how many bytes matched.
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }
}
