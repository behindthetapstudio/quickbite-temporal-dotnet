using Microsoft.Extensions.Logging;
using Temporalio.Activities;

namespace QuickBite.Core.Activities;

public class CustomerActivities(IOrderEventPublisher events)
{
    [Activity]
    public Task SendOtpAsync(string orderId, string phone, string otp)
    {
        // Real app: SMS / WhatsApp provider.
        ActivityExecutionContext.Current.Logger.LogInformation(
            "SMS to {Phone}: your QuickBite delivery OTP for {OrderId} is {Otp}", phone, orderId, otp);
        return Task.CompletedTask;
    }

    [Activity]
    public async Task SendReceiptAsync(string orderId, string phone, decimal amount)
    {
        ActivityExecutionContext.Current.Logger.LogInformation(
            "SMS to {Phone}: QuickBite receipt for {OrderId}: Rs {Amount} paid.", phone, orderId, amount);
        await events.PublishAsync(
            new OrderEvent(orderId, OrderStage.Delivered, $"Receipt sent to {phone}", null, null, DateTime.UtcNow),
            ActivityExecutionContext.Current.CancellationToken);
    }

    [Activity]
    public async Task RequestFeedbackAsync(string orderId, string phone, string restaurantName, string riderName)
    {
        ActivityExecutionContext.Current.Logger.LogInformation(
            "SMS to {Phone}: rate {Restaurant} and your rider {Rider}", phone, restaurantName, riderName);
        await events.PublishAsync(
            new OrderEvent(orderId, OrderStage.Delivered, $"Feedback request sent (rate {restaurantName} & {riderName})", null, null, DateTime.UtcNow),
            ActivityExecutionContext.Current.CancellationToken);
    }
}
