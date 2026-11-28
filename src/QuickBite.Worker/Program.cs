using System.Net.Http.Headers;
using System.Text;
using QuickBite.Core;
using QuickBite.Core.Activities;
using QuickBite.Core.Workflows;
using QuickBite.Worker.Infrastructure;
using Temporalio.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

var temporalAddress = builder.Configuration["Temporal:Address"] ?? "localhost:7233";
var temporalNamespace = builder.Configuration["Temporal:Namespace"] ?? "default";
var webBaseUrl = builder.Configuration["WebBaseUrl"] ?? "http://localhost:5190";
var paymentProvider = builder.Configuration["Payments:Provider"] ?? "Fake";

// ---------- Infrastructure behind the activity interfaces ----------
builder.Services.AddSingleton<IRiderRegistry, InMemoryRiderRegistry>();
builder.Services.AddHttpClient<IOrderEventPublisher, HttpOrderEventPublisher>(c => c.BaseAddress = new Uri(webBaseUrl));

if (paymentProvider.Equals("Razorpay", StringComparison.OrdinalIgnoreCase))
{
    // Keys come from user-secrets in development (never commit them):
    //   dotnet user-secrets set "Razorpay:KeyId" "rzp_test_xxx"     --project src/QuickBite.Worker
    //   dotnet user-secrets set "Razorpay:KeySecret" "xxxx"         --project src/QuickBite.Worker
    var keyId = builder.Configuration["Razorpay:KeyId"];
    var keySecret = builder.Configuration["Razorpay:KeySecret"];
    if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(keySecret))
        throw new InvalidOperationException("Payments:Provider is Razorpay but Razorpay:KeyId / Razorpay:KeySecret are not set. See docs/PAYMENTS.md.");

    builder.Services.AddHttpClient<IPaymentGateway, RazorpayGateway>(c =>
    {
        c.BaseAddress = new Uri("https://api.razorpay.com/v1/");
        c.Timeout = TimeSpan.FromSeconds(10);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes($"{keyId}:{keySecret}")));
    });
}
else
{
    builder.Services.AddSingleton<IPaymentGateway, FakePaymentGateway>();
}

// ---------- The Temporal worker, hosted as a BackgroundService ----------
builder.Services
    .AddHostedTemporalWorker(
        clientTargetHost: temporalAddress,
        clientNamespace: temporalNamespace,
        taskQueue: TaskQueues.Orders)
    .AddScopedActivities<OrderActivities>()
    .AddScopedActivities<DispatchActivities>()
    .AddScopedActivities<PaymentActivities>()
    .AddScopedActivities<CustomerActivities>()
    .AddWorkflow<FoodOrderWorkflow>();

var host = builder.Build();
host.Services.GetRequiredService<ILogger<Program>>().LogInformation(
    "QuickBite worker polling '{Queue}' on {Address} with {Provider} payments", TaskQueues.Orders, temporalAddress, paymentProvider);
host.Run();
