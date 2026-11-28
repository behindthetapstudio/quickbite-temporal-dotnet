namespace QuickBite.Web.Services;

/// <summary>Bound from the "Payments" + "Razorpay" config sections. Secrets live in user-secrets, not appsettings.</summary>
public class PaymentOptions
{
    public string Provider { get; set; } = "Fake";

    /// <summary>Public key id (rzp_test_...). Safe to send to the browser.</summary>
    public string KeyId { get; set; } = "";

    /// <summary>API secret. Server only. Used to verify the checkout signature.</summary>
    public string KeySecret { get; set; } = "";

    /// <summary>Webhook secret you typed in the Razorpay dashboard. Used to verify webhooks.</summary>
    public string WebhookSecret { get; set; } = "";

    public bool IsRazorpay => Provider.Equals("Razorpay", StringComparison.OrdinalIgnoreCase);
}
