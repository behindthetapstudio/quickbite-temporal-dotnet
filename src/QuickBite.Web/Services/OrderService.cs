using QuickBite.Core;
using QuickBite.Core.Workflows;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Exceptions;

namespace QuickBite.Web.Services;

/// <summary>All Temporal client calls in one place: start, query, signal, update, list.</summary>
public class OrderService(ITemporalClient client)
{
    private const string RunningOrders = "WorkflowType = 'FoodOrderWorkflow' AND ExecutionStatus = 'Running'";

    public static string NewOrderId() =>
        $"QB-{DateTime.UtcNow:yyMMdd}-{Random.Shared.Next(1000, 9999)}";

    public async Task<string> PlaceOrderAsync(FoodOrder order)
    {
        // Workflow ID = business ID. Temporal rejects a duplicate start, so a double-click can't create two orders.
        var handle = await client.StartWorkflowAsync(
            (FoodOrderWorkflow wf) => wf.RunAsync(order),
            new WorkflowOptions(id: order.OrderId, taskQueue: TaskQueues.Orders));
        return handle.Id;
    }

    public Task<OrderStatus> GetStatusAsync(string id) =>
        Handle(id).QueryAsync(wf => wf.GetStatus());

    // ----- customer -----
    public Task<string> CancelAsync(string id, string reason) =>
        Unwrap(() => Handle(id).ExecuteUpdateAsync(wf => wf.CancelAsync(reason)));

    // ----- payment (from checkout callback, webhook, or the simulator) -----
    public Task ReportPaymentAsync(string orderId, PaymentNotice notice) =>
        Handle(orderId).SignalAsync(wf => wf.PaymentReceivedAsync(notice));

    // ----- restaurant -----
    public Task<string> AcceptOrderAsync(string id, string restaurantId, int minutes) =>
        Unwrap(() => Handle(id).ExecuteUpdateAsync(wf => wf.AcceptOrderAsync(restaurantId, minutes)));

    public Task RejectOrderAsync(string id, string restaurantId, string reason) =>
        Handle(id).SignalAsync(wf => wf.RejectOrderAsync(restaurantId, reason));

    public Task MarkFoodReadyAsync(string id, string restaurantId) =>
        Handle(id).SignalAsync(wf => wf.MarkFoodReadyAsync(restaurantId));

    // ----- rider -----
    public Task<DeliveryJob> AcceptDeliveryAsync(string id, string riderId) =>
        Unwrap(() => Handle(id).ExecuteUpdateAsync(wf => wf.AcceptDeliveryAsync(riderId)));

    public Task DeclineDeliveryAsync(string id, string riderId) =>
        Handle(id).SignalAsync(wf => wf.DeclineDeliveryAsync(riderId));

    public Task MarkPickedUpAsync(string id, string riderId) =>
        Handle(id).SignalAsync(wf => wf.MarkPickedUpAsync(riderId));

    public Task<string> ConfirmDeliveryAsync(string id, string riderId, string otp) =>
        Unwrap(() => Handle(id).ExecuteUpdateAsync(wf => wf.ConfirmDeliveryAsync(riderId, otp)));

    // ----- lists (Temporal visibility API, no database of our own) -----
    public async Task<List<WorkflowSummary>> ListRecentAsync(int max = 25)
    {
        var list = new List<WorkflowSummary>();
        await foreach (var wf in client.ListWorkflowsAsync("WorkflowType = 'FoodOrderWorkflow'"))
        {
            list.Add(new WorkflowSummary(wf.Id, wf.Status, wf.StartTime));
            if (list.Count >= max) break;
        }
        return list.OrderByDescending(w => w.StartedAt).ToList();
    }

    /// <summary>Running orders that match a filter, rebuilt from queries, so a page refresh loses nothing.</summary>
    public async Task<List<OrderStatus>> RunningOrdersAsync(Func<OrderStatus, bool> filter)
    {
        var result = new List<OrderStatus>();
        await foreach (var wf in client.ListWorkflowsAsync(RunningOrders))
        {
            try
            {
                var s = await GetStatusAsync(wf.Id);
                if (filter(s)) result.Add(s);
            }
            catch (TemporalException)
            {
                // Worker offline: queries need a worker. Skip; we refresh on the next event.
            }
        }
        return result;
    }

    public Task<List<OrderStatus>> OrdersForRestaurantAsync(string restaurantId) =>
        RunningOrdersAsync(s => s.RestaurantId == restaurantId &&
                                s.Stage is OrderStage.AwaitingRestaurant or OrderStage.Preparing);

    public Task<List<OrderStatus>> JobsForRiderAsync(string riderId) =>
        RunningOrdersAsync(s =>
            (s.Stage == OrderStage.AwaitingRiderResponse && s.OfferedRiderId == riderId) ||
            (s.RiderId == riderId && s.Stage is OrderStage.RiderAssigned or OrderStage.PickedUp));

    private WorkflowHandle<FoodOrderWorkflow> Handle(string id) =>
        client.GetWorkflowHandle<FoodOrderWorkflow>(id);

    /// <summary>Turns "update rejected by validator" into a friendly message.</summary>
    private static async Task<T> Unwrap<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (WorkflowUpdateFailedException ex)
        {
            throw new InvalidOperationException(ex.InnerException?.Message ?? ex.Message, ex);
        }
    }
}

public record WorkflowSummary(string Id, WorkflowExecutionStatus Status, DateTime StartedAt);
