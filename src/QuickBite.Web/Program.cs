using System.Text.Json;
using Microsoft.Extensions.Options;
using QuickBite.Core;
using QuickBite.Web.Components;
using QuickBite.Web.Services;
using Temporalio.Exceptions;
using Temporalio.Extensions.Hosting;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// Temporal client (connects lazily, shared across the app)
builder.Services.AddTemporalClient(
    config["Temporal:Address"] ?? "localhost:7233",
    config["Temporal:Namespace"] ?? "default");

// Payments: "Fake" (default) or "Razorpay". Secrets come from user-secrets; see docs/PAYMENTS.md.
builder.Services.Configure<PaymentOptions>(o =>
{
    o.Provider = config["Payments:Provider"] ?? "Fake";
    o.KeyId = config["Razorpay:KeyId"] ?? "";
    o.KeySecret = config["Razorpay:KeySecret"] ?? "";
    o.WebhookSecret = config["Razorpay:WebhookSecret"] ?? "";
});

builder.Services.AddSingleton<LiveEventBus>();
builder.Services.AddScoped<OrderService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
}

app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

// ---------- Internal: worker -> web realtime push ----------
app.MapPost("/internal/events", (OrderEvent e, LiveEventBus bus) =>
{
    bus.Publish(e);
    return Results.Accepted();
}).DisableAntiforgery();

// ---------- Razorpay webhook: verify signature on the RAW body, then signal the workflow ----------
// Dashboard -> Webhooks -> URL https://<your-dev-tunnel>/webhooks/razorpay, event "order.paid".
app.MapPost("/webhooks/razorpay", async (HttpRequest request, IOptions<PaymentOptions> options,
    OrderService orders, ILogger<Program> logger) =>
{
    using var reader = new StreamReader(request.Body);
    var raw = await reader.ReadToEndAsync();                       // must be the exact bytes Razorpay signed
    var signature = request.Headers["X-Razorpay-Signature"].ToString();

    if (!PaymentSignatures.VerifyWebhook(raw, signature, options.Value.WebhookSecret))
    {
        logger.LogWarning("Rejected webhook with bad signature");
        return Results.BadRequest();
    }

    using var doc = JsonDocument.Parse(raw);
    var root = doc.RootElement;
    if (root.GetProperty("event").GetString() != "order.paid") return Results.Ok(); // not interested

    var payload = root.GetProperty("payload");
    var rzpOrder = payload.GetProperty("order").GetProperty("entity");
    var payment = payload.GetProperty("payment").GetProperty("entity");
    var ourOrderId = rzpOrder.GetProperty("receipt").GetString()!;   // we set receipt = our order id

    try
    {
        // Razorpay may deliver the same webhook more than once; the workflow ignores duplicates.
        await orders.ReportPaymentAsync(ourOrderId, new PaymentNotice(
            rzpOrder.GetProperty("id").GetString()!, payment.GetProperty("id").GetString()!, "webhook"));
    }
    catch (RpcException ex) when (ex.Code == RpcException.StatusCode.NotFound)
    {
        logger.LogWarning("Webhook for unknown order {OrderId}", ourOrderId);
    }

    // Answer fast with 2xx, or Razorpay will retry and eventually disable the webhook.
    return Results.Ok();
}).DisableAntiforgery();

// ---------- Public REST API (Postman / curl demos, a future mobile app) ----------
var api = app.MapGroup("/api/orders").DisableAntiforgery();

api.MapPost("/", async (FoodOrder order, OrderService orders) =>
{
    var id = await orders.PlaceOrderAsync(order);
    return Results.Created($"/api/orders/{id}", new { id });
});

api.MapGet("/{id}", async (string id, OrderService orders) =>
    Results.Ok(await orders.GetStatusAsync(id)));

api.MapPost("/{id}/cancel", async (string id, string? reason, OrderService orders) =>
    Results.Ok(new { message = await orders.CancelAsync(id, reason ?? "Cancelled via API") }));

app.Run();
