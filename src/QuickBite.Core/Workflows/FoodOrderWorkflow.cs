using Microsoft.Extensions.Logging;
using QuickBite.Core.Activities;
using Temporalio.Common;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace QuickBite.Core.Workflows;

/// <summary>
/// One workflow execution = one food order, from "Place order" to "Rate your meal".
/// It waits on three parties (customer, restaurant, rider), survives worker crashes and
/// redeploys, and holds no thread or DB lock while it waits.
///
/// RULES FOR WORKFLOW CODE (determinism):
///   - no DateTime.Now, Guid.NewGuid, Random, Task.Delay, Task.Run, HttpClient, DB calls
///   - use Workflow.UtcNow, Workflow.Random, Workflow.DelayAsync, Workflow.WaitConditionAsync
///   - all I/O goes through activities
/// </summary>
[Workflow]
public class FoodOrderWorkflow
{
    // ---------- activity options: timeouts + retry policies ----------
    private static ActivityOptions Standard => new()
    {
        StartToCloseTimeout = TimeSpan.FromSeconds(10),
        RetryPolicy = new RetryPolicy
        {
            InitialInterval = TimeSpan.FromSeconds(1),
            BackoffCoefficient = 2,
            MaximumInterval = TimeSpan.FromSeconds(30),
        },
    };

    private static ActivityOptions Payments => new()
    {
        StartToCloseTimeout = TimeSpan.FromSeconds(15),
        RetryPolicy = new RetryPolicy
        {
            InitialInterval = TimeSpan.FromSeconds(2),
            BackoffCoefficient = 2,
            MaximumInterval = TimeSpan.FromMinutes(1),
            MaximumAttempts = 10,
            NonRetryableErrorTypes = [PaymentActivities.GatewayRejected],
        },
    };

    // Live UI pushes are nice-to-have: give up quickly, never block the order.
    private static ActivityOptions BestEffort => new()
    {
        StartToCloseTimeout = TimeSpan.FromSeconds(5),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 3 },
    };

    // ---------- workflow state (rebuilt automatically by replay after a crash) ----------
    private readonly List<TimelineEntry> timeline = [];
    private FoodOrder order = null!;
    private Restaurant restaurant = null!;
    private OrderSettings settings = new();
    private OrderStage stage = OrderStage.Placed;
    private OrderQuote? quote;
    private string? gatewayOrderId;
    private PaymentNotice? pendingPayment;   // set by the PaymentReceived signal, verified by an activity
    private string? paymentId;               // set only after server-side verification
    private decimal refunded;

    private Decision? restaurantDecision;
    private string? rejectReason;
    private int? prepMinutes;
    private bool foodReady;

    private RiderInfo? offeredRider;
    private Decision? riderDecision;
    private RiderInfo? rider;
    private int riderOffers;
    private bool pickedUp;
    private string? otp;
    private bool delivered;

    private bool cancelRequested;
    private string? cancelReason;

    [WorkflowRun]
    public async Task<OrderResult> RunAsync(FoodOrder input)
    {
        order = input;
        restaurant = RestaurantDirectory.Get(input.RestaurantId);
        settings = input.Settings ?? new OrderSettings();

        await AdvanceAsync(OrderStage.Placed, $"Order placed by {input.CustomerName} at {restaurant.Name}");

        // ---- 1. Price the order ----
        var restaurantId = input.RestaurantId;
        var lines = input.Lines;
        var deliverTo = input.DeliveryLocation;
        quote = await Workflow.ExecuteActivityAsync(
            (OrderActivities a) => a.PriceOrderAsync(restaurantId, lines, deliverTo), Standard);
        var total = quote.Total;

        // ---- 2. Create a payment order at the gateway (retried on timeouts, fails fast on 4xx) ----
        try
        {
            gatewayOrderId = await Workflow.ExecuteActivityAsync(
                (PaymentActivities a) => a.CreatePaymentOrderAsync(input.OrderId, total, settings.SimulateFlakyPayments),
                Payments);
        }
        catch (ActivityFailureException ex) when (ex.InnerException is ApplicationFailureException { ErrorType: PaymentActivities.GatewayRejected })
        {
            await AdvanceAsync(OrderStage.PaymentFailed, $"Payment gateway rejected the request: {ex.InnerException.Message}");
            return Result(0, "Payment setup failed");
        }

        // ---- 3. Wait for the customer to pay: signal (checkout/webhook) OR polling, whichever comes first ----
        await AdvanceAsync(OrderStage.AwaitingPayment,
            $"Pay Rs {total} ({quote.Summary} + Rs {quote.DeliveryFee} delivery) within {settings.PaymentWindowSeconds}s");

        if (!await WaitForPaymentAsync(total))
        {
            if (cancelRequested)
            {
                await AdvanceAsync(OrderStage.Cancelled, refunded > 0
                    ? $"Cancelled while paying. Rs {refunded} refunded."
                    : "Cancelled before payment. Nothing was charged.");
                return Result(0, "Cancelled");
            }
            await AdvanceAsync(OrderStage.PaymentExpired, "Payment not received in time. Order cancelled, nothing charged.");
            return Result(0, "Payment expired");
        }

        await AdvanceAsync(OrderStage.Paid, $"Rs {total} paid (payment {paymentId})");

        // ---- 4. Restaurant must accept within N seconds (human-in-the-loop + durable timer) ----
        await AdvanceAsync(OrderStage.AwaitingRestaurant,
            $"Waiting for {restaurant.Name} to accept ({settings.RestaurantAcceptSeconds}s)", restaurantId: restaurant.Id);

        var answered = await Workflow.WaitConditionAsync(
            () => restaurantDecision is not null || cancelRequested,
            TimeSpan.FromSeconds(settings.RestaurantAcceptSeconds));

        if (cancelRequested) return await CompensateAsync();

        if (restaurantDecision != Decision.Accepted)
        {
            // No answer counts as a rejection. Close the window so a late Accept is refused.
            restaurantDecision ??= Decision.Rejected;
            await RefundAsync(total, "Restaurant rejected the order");
            await AdvanceAsync(OrderStage.RestaurantRejected, answered
                ? $"{restaurant.Name} couldn't take the order ({rejectReason}). Rs {total} refunded."
                : $"{restaurant.Name} didn't respond in time. Rs {total} refunded.");
            return Result(0, "Restaurant rejected");
        }

        // ---- 5. Kitchen: wait for "food ready", escalate if the kitchen is slow ----
        await AdvanceAsync(OrderStage.Preparing, $"{restaurant.Name} is preparing your food (~{prepMinutes} min)", restaurantId: restaurant.Id);

        var readyInTime = await Workflow.WaitConditionAsync(
            () => foodReady || cancelRequested, TimeSpan.FromSeconds(settings.KitchenSlaSeconds));
        if (!readyInTime)
        {
            var rid = restaurant.Id;
            await Workflow.ExecuteActivityAsync((OrderActivities a) => a.EscalateSlowKitchenAsync(input.OrderId, rid), Standard);
            await NoteAsync("Kitchen is running late. Support has called the restaurant.");
            await Workflow.WaitConditionAsync(() => foodReady || cancelRequested);
        }

        if (cancelRequested) return await CompensateAsync();

        // ---- 6. Rider dispatch: offer to nearest rider, wait with timeout, move on ----
        var tried = new List<string>();
        while (rider is null)
        {
            if (cancelRequested) return await CompensateAsync();

            if (riderOffers >= settings.MaxRiderOffers)
            {
                await RefundAsync(total, "No rider available");
                await AdvanceAsync(OrderStage.NoRiderFound, $"No rider accepted after {riderOffers} offers. Rs {total} refunded.");
                return Result(0, "No rider found");
            }

            await AdvanceAsync(OrderStage.SearchingRider, "Food is ready. Finding the nearest rider…");
            var near = restaurant.Location;
            var exclude = tried.ToList();
            var candidate = await Workflow.ExecuteActivityAsync(
                (DispatchActivities a) => a.FindNearestRiderAsync(near, exclude), Standard);

            if (candidate is null)
            {
                riderOffers++;
                tried.Clear(); // riders who declined earlier may be the only ones left
                await NoteAsync("No free riders nearby. Retrying in 15s");
                await Workflow.WaitConditionAsync(() => cancelRequested, TimeSpan.FromSeconds(15));
                continue;
            }

            tried.Add(candidate.Id);
            var candidateId = candidate.Id;
            var reserved = await Workflow.ExecuteActivityAsync(
                (DispatchActivities a) => a.ReserveRiderAsync(candidateId, input.OrderId), Standard);
            if (!reserved) continue; // another order grabbed this rider first

            riderOffers++;
            offeredRider = candidate;
            riderDecision = null;
            var km = Geo.DistanceKm(candidate.Location, restaurant.Location);
            await AdvanceAsync(OrderStage.AwaitingRiderResponse,
                $"Offer #{riderOffers} sent to {candidate.Name} ({km:0.0} km from restaurant)", riderId: candidate.Id);

            var riderAnswered = await Workflow.WaitConditionAsync(
                () => riderDecision is not null || cancelRequested,
                TimeSpan.FromSeconds(settings.RiderOfferSeconds));

            // Close the offer BEFORE the next await, so a late Accept is rejected by the validator.
            offeredRider = null;

            if (riderDecision == Decision.Accepted)
            {
                rider = candidate;
                break;
            }

            await Workflow.ExecuteActivityAsync(
                (DispatchActivities a) => a.ReleaseRiderAsync(candidateId, input.OrderId), Standard);
            await NoteAsync(!riderAnswered ? $"{candidate.Name} didn't respond in time"
                : riderDecision == Decision.Rejected ? $"{candidate.Name} declined"
                : "Offer withdrawn");
        }

        // ---- 7. Pickup + delivery with OTP ----
        await AdvanceAsync(OrderStage.RiderAssigned, $"{rider.Name} ({rider.Vehicle}) is heading to {restaurant.Name}", riderId: rider.Id);
        await Workflow.WaitConditionAsync(() => pickedUp || cancelRequested);
        if (cancelRequested && !pickedUp) return await CompensateAsync();

        // Workflow.Random is deterministic: replay produces the same OTP. Random.Shared would not.
        otp = Workflow.Random.Next(1000, 10000).ToString();
        var code = otp;
        await Workflow.ExecuteActivityAsync((CustomerActivities a) => a.SendOtpAsync(input.OrderId, input.Phone, code), Standard);
        await AdvanceAsync(OrderStage.PickedUp, $"{rider.Name} picked up your order and is on the way. OTP sent by SMS.", riderId: rider.Id);

        await Workflow.WaitConditionAsync(() => delivered);

        var riderId = rider.Id;
        await Workflow.ExecuteActivityAsync((DispatchActivities a) => a.ReleaseRiderAsync(riderId, input.OrderId), Standard);
        await AdvanceAsync(OrderStage.Delivered, $"Delivered by {rider.Name}. Enjoy your meal!", riderId: rider.Id);
        await Workflow.ExecuteActivityAsync((CustomerActivities a) => a.SendReceiptAsync(input.OrderId, input.Phone, total), Standard);

        // ---- 8. Long durable sleep: in production this would be hours ----
        await Workflow.DelayAsync(TimeSpan.FromSeconds(settings.FeedbackDelaySeconds));
        var restaurantName = restaurant.Name;
        var riderName = rider.Name;
        await Workflow.ExecuteActivityAsync(
            (CustomerActivities a) => a.RequestFeedbackAsync(input.OrderId, input.Phone, restaurantName, riderName), Standard);

        return Result(total, $"Delivered by {rider.Name}");
    }

    // ================= Query =================

    /// <summary>Query: read-only snapshot. Never mutates state, never awaits.</summary>
    [WorkflowQuery]
    public OrderStatus GetStatus() => new(
        Workflow.Info.WorkflowId,
        stage,
        order?.CustomerName ?? "",
        restaurant?.Id ?? "",
        restaurant?.Name ?? "",
        order?.DeliveryAddress ?? "",
        quote?.Summary ?? "",
        quote?.Total,
        quote?.DeliveryFee,
        gatewayOrderId,
        paymentId,
        refunded,
        prepMinutes,
        offeredRider?.Id,
        rider?.Id,
        rider?.Name,
        otp,
        riderOffers,
        timeline.ToList());

    // ================= Restaurant messages =================

    /// <summary>Update validator: runs first. Throwing rejects the update; nothing is written to history.</summary>
    [WorkflowUpdateValidator(nameof(AcceptOrderAsync))]
    public void ValidateAcceptOrder(string restaurantId, int minutes)
    {
        if (restaurantId != restaurant.Id) throw new InvalidOperationException("This order belongs to another restaurant.");
        if (stage != OrderStage.AwaitingRestaurant || restaurantDecision is not null)
            throw new InvalidOperationException("This order can no longer be accepted (it timed out or was cancelled).");
        if (minutes is < 5 or > 90) throw new ArgumentOutOfRangeException(nameof(minutes), "Prep time must be 5–90 minutes.");
    }

    /// <summary>Update: like a signal, but the caller gets a result (or a rejection) back.</summary>
    [WorkflowUpdate]
    public Task<string> AcceptOrderAsync(string restaurantId, int minutes)
    {
        restaurantDecision = Decision.Accepted;
        prepMinutes = minutes;
        return Task.FromResult($"Accepted. Customer told ~{minutes} min.");
    }

    /// <summary>Signal: fire-and-forget message into the running workflow.</summary>
    [WorkflowSignal]
    public Task RejectOrderAsync(string restaurantId, string reason)
    {
        if (restaurantId == restaurant.Id && stage == OrderStage.AwaitingRestaurant && restaurantDecision is null)
        {
            restaurantDecision = Decision.Rejected;
            rejectReason = string.IsNullOrWhiteSpace(reason) ? "busy" : reason;
        }
        return Task.CompletedTask;
    }

    [WorkflowSignal]
    public Task MarkFoodReadyAsync(string restaurantId)
    {
        if (restaurantId == restaurant.Id && stage == OrderStage.Preparing) foodReady = true;
        return Task.CompletedTask;
    }

    // ================= Rider messages =================

    [WorkflowUpdateValidator(nameof(AcceptDeliveryAsync))]
    public void ValidateAcceptDelivery(string riderId)
    {
        if (offeredRider is null || offeredRider.Id != riderId)
            throw new InvalidOperationException("This delivery is no longer offered to you (it expired or was cancelled).");
    }

    [WorkflowUpdate]
    public Task<DeliveryJob> AcceptDeliveryAsync(string riderId)
    {
        riderDecision = Decision.Accepted;
        return Task.FromResult(new DeliveryJob(
            order.OrderId, restaurant.Name, restaurant.Area, order.CustomerName, order.DeliveryAddress, quote?.Summary ?? ""));
    }

    [WorkflowSignal]
    public Task DeclineDeliveryAsync(string riderId)
    {
        if (offeredRider?.Id == riderId) riderDecision = Decision.Rejected;
        return Task.CompletedTask;
    }

    [WorkflowSignal]
    public Task MarkPickedUpAsync(string riderId)
    {
        if (rider?.Id == riderId && stage == OrderStage.RiderAssigned) pickedUp = true;
        return Task.CompletedTask;
    }

    [WorkflowUpdateValidator(nameof(ConfirmDeliveryAsync))]
    public void ValidateConfirmDelivery(string riderId, string enteredOtp)
    {
        if (rider?.Id != riderId || stage != OrderStage.PickedUp)
            throw new InvalidOperationException("You can't complete this delivery.");
        if (enteredOtp?.Trim() != otp)
            throw new InvalidOperationException("Wrong OTP. Ask the customer for the 4-digit code.");
    }

    [WorkflowUpdate]
    public Task<string> ConfirmDeliveryAsync(string riderId, string enteredOtp)
    {
        delivered = true;
        return Task.FromResult("Delivery confirmed. Thank you!");
    }

    // ================= Payment messages =================

    /// <summary>
    /// Sent by the web app when the Razorpay checkout succeeds (after checking its signature)
    /// and again when the order.paid webhook arrives. Duplicates are ignored, so delivering the
    /// same payment twice is harmless (idempotent signal handling).
    /// </summary>
    [WorkflowSignal]
    public Task PaymentReceivedAsync(PaymentNotice notice)
    {
        if (paymentId is null && pendingPayment is null && notice.GatewayOrderId == gatewayOrderId)
        {
            pendingPayment = notice;
        }
        return Task.CompletedTask;
    }

    // ================= Customer messages =================

    [WorkflowUpdateValidator(nameof(CancelAsync))]
    public void ValidateCancel(string reason)
    {
        if (cancelRequested) throw new InvalidOperationException("Already cancelled.");
        if (pickedUp || stage >= OrderStage.PickedUp)
            throw new InvalidOperationException("Your food is already on its way, so the order can't be cancelled now.");
    }

    [WorkflowUpdate]
    public Task<string> CancelAsync(string reason)
    {
        cancelRequested = true;
        cancelReason = string.IsNullOrWhiteSpace(reason) ? "No reason given" : reason;
        return Task.FromResult(
            paymentId is null ? "Cancelled. Nothing was charged."
            : restaurantDecision == Decision.Accepted
                ? $"Cancelled. The restaurant had already started cooking, so only the Rs {quote?.DeliveryFee} delivery fee is refunded."
                : $"Cancelled. Rs {quote?.Total} will be refunded to your original payment method.");
    }

    // ================= Helpers =================

    /// <summary>
    /// Waits for payment until the window closes. Two ways in:
    ///  1. push: a PaymentReceived signal (checkout callback or webhook) and
    ///  2. pull: every 20s with no signal, ask the gateway directly (covers lost webhooks / closed browsers).
    /// Either way, an activity verifies the payment server-side before we believe it.
    /// </summary>
    private async Task<bool> WaitForPaymentAsync(decimal total)
    {
        var deadline = Workflow.UtcNow.AddSeconds(settings.PaymentWindowSeconds);
        var gwOrder = gatewayOrderId!;

        while (paymentId is null && !cancelRequested)
        {
            var remaining = deadline - Workflow.UtcNow;
            if (remaining <= TimeSpan.Zero) break;
            var wait = remaining < TimeSpan.FromSeconds(20) ? remaining : TimeSpan.FromSeconds(20);

            await Workflow.WaitConditionAsync(() => pendingPayment is not null || cancelRequested, wait);
            if (cancelRequested) break;

            string? candidate;
            string source;
            if (pendingPayment is not null)
            {
                candidate = pendingPayment.PaymentId;
                source = pendingPayment.Source;
            }
            else
            {
                candidate = await Workflow.ExecuteActivityAsync((PaymentActivities a) => a.FindPaidPaymentAsync(gwOrder), Payments);
                source = "polling the gateway";
            }

            if (candidate is null) continue;

            var verified = await Workflow.ExecuteActivityAsync(
                (PaymentActivities a) => a.VerifyAndCapturePaymentAsync(gwOrder, candidate, total), Payments);
            if (verified)
            {
                paymentId = candidate;
                await NoteAsync($"Payment {candidate} confirmed via {source}");
            }
            else
            {
                pendingPayment = null;
                await NoteAsync($"Payment {candidate} could not be verified. Still waiting.");
            }
        }

        // A payment can land in the same instant the customer cancels: refund it rather than lose it.
        if (cancelRequested && paymentId is not null)
        {
            await RefundAsync(total, "Cancelled while paying");
            return false;
        }

        return paymentId is not null;
    }

    /// <summary>Saga compensation: undo what was done, in reverse order.</summary>
    private async Task<OrderResult> CompensateAsync()
    {
        if (rider is not null)
        {
            var riderId = rider.Id;
            await Workflow.ExecuteActivityAsync((DispatchActivities a) => a.ReleaseRiderAsync(riderId, order.OrderId), Standard);
        }

        var total = quote!.Total;
        decimal refund;
        if (restaurantDecision == Decision.Accepted)
        {
            var rid = restaurant.Id;
            await Workflow.ExecuteActivityAsync((OrderActivities a) => a.NotifyRestaurantCancelledAsync(order.OrderId, rid), Standard);
            refund = quote.DeliveryFee; // food was cooked: customer pays for it
        }
        else
        {
            refund = total;
        }

        await RefundAsync(refund, $"Customer cancelled: {cancelReason}");
        var charged = total - refund;

        await AdvanceAsync(OrderStage.Cancelled,
            $"Cancelled by customer ({cancelReason}). Rs {refund} refunded" + (charged > 0 ? $", Rs {charged} kept for food already cooked." : "."));
        return Result(charged, "Cancelled");
    }

    private async Task RefundAsync(decimal amount, string reason)
    {
        if (paymentId is null || amount <= 0) return;
        var pid = paymentId;
        await Workflow.ExecuteActivityAsync((PaymentActivities a) => a.RefundAsync(pid, amount, reason), Payments);
        refunded = amount;
    }

    private Task AdvanceAsync(OrderStage newStage, string message, string? restaurantId = null, string? riderId = null)
    {
        stage = newStage;
        return NoteAsync(message, restaurantId, riderId);
    }

    private async Task NoteAsync(string message, string? restaurantId = null, string? riderId = null)
    {
        var entry = new TimelineEntry(Workflow.UtcNow, message);
        timeline.Add(entry);
        Workflow.Logger.LogInformation("[{OrderId}] {Stage}: {Message}", Workflow.Info.WorkflowId, stage, message);

        var orderEvent = new OrderEvent(Workflow.Info.WorkflowId, stage, message, restaurantId, riderId, entry.At);
        try
        {
            await Workflow.ExecuteActivityAsync((DispatchActivities a) => a.PublishOrderEventAsync(orderEvent), BestEffort);
        }
        catch (ActivityFailureException)
        {
            // Web app down? Fine: screens catch up through the GetStatus query.
            Workflow.Logger.LogWarning("Live update could not be delivered; continuing.");
        }
    }

    private OrderResult Result(decimal charged, string summary) =>
        new(Workflow.Info.WorkflowId, stage, charged, summary);
}
