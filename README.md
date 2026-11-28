# 🍛 QuickBite: durable, realtime food delivery with Temporal + .NET 10

An end-to-end sample for learning **Temporal** in **.NET**. A customer orders food and pays through **Razorpay** (real test mode) or a built-in fake gateway. The restaurant must accept within a time limit, and the kitchen is chased if it runs late. The order goes to the nearest rider, one rider at a time with a timeout. Delivery is confirmed with an OTP. Cancellations and failures trigger automatic refunds. A feedback request goes out later. All of it keeps working through crashes, restarts and redeploys.

```
 Browsers (Blazor)              QuickBite.Web                 Temporal Server            QuickBite.Worker
 ┌────────────────┐ SignalR ┌──────────────────────┐  gRPC  ┌───────────────┐  poll   ┌────────────────────────┐
 │ Customer       │◄───────►│ Pages + REST API     │───────►│ event history │◄───────►│ FoodOrderWorkflow      │
 │ Restaurant app │         │ ITemporalClient      │ start/ │ timers        │         │ Order / Dispatch /     │
 │ Rider app      │         │ LiveEventBus ◄───────┼signal/─│ task queues   │         │ Payment / Customer     │
 │ Ops dashboard  │         └──────────▲───────────┘ update/└───────────────┘         │ activities             │
 └────────────────┘                    │             query                            └───────────┬────────────┘
                                       └──────────── POST /internal/events (live push) ───────────┘
```

## Projects
| Project | Type | Responsibility |
|---|---|---|
| `QuickBite.Core` | class library | Models, `FoodOrderWorkflow`, activities, interfaces |
| `QuickBite.Worker` | .NET Worker Service | Hosts the Temporal worker + infrastructure (rider registry, Razorpay / fake payment gateway, event publisher) |
| `QuickBite.Web` | Blazor Web App (Interactive Server) | Customer, restaurant, rider and ops screens, Razorpay checkout + webhook, `/api/orders` REST API |

## Temporal features covered
Workflows · activities · retry policies · non-retryable errors · durable timers · `WaitConditionAsync` with timeout · signals · updates + validators (late accept, wrong OTP) · queries · visibility (`ListWorkflowsAsync`) · payment webhooks → signals · polling reconciliation · idempotent refunds · saga compensation · deterministic `Workflow.Random` · long sleeps · business IDs as workflow IDs · DI-hosted workers.

## Quick start
See **[docs/SETUP.md](docs/SETUP.md)** for installs and **[docs/PAYMENTS.md](docs/PAYMENTS.md)** to switch on real Razorpay test payments (the app uses the fake gateway until you do). Then:
```bash
temporal server start-dev --db-filename quickbite.db   # terminal 1
dotnet run --project src/QuickBite.Worker              # terminal 2
dotnet run --project src/QuickBite.Web                 # terminal 3 → http://localhost:5190
```

## Demo script (6 minutes)
1. **Order** 2 × Masala Dosa from Namma Dosa Corner. The timeline shows the gateway call retried twice, then succeeding. **Pay** with UPI `success@razorpay` (or the simulated button).
2. **Restaurant app → Namma Dosa Corner**: a pulsing order card appears. **Accept** with 15 min.
3. **Stop the worker** (Ctrl+C). Tap **Food is ready**. Nothing happens yet, because Temporal has stored the signal.
4. **Start the worker** again. The order moves on to "Finding rider". Nothing was lost.
5. **Rider app → Arjun**: ignore the offer for 30s and watch it move to the next rider. Accept as that rider.
6. **Picked up**: the customer screen shows the OTP. Enter a wrong OTP and it is rejected by the update validator. Enter the right one and the order is delivered.
7. 60s later the feedback SMS goes out. Open the workflow in the **Temporal UI** and walk through the history.

Try also: paying with `failure@razorpay` then retrying, closing the checkout tab right after paying (polling picks it up), not paying at all (order expires), letting the restaurant timer run out, and cancelling before and after the restaurant accepts (full vs partial refund).

## REST API
```bash
curl -X POST http://localhost:5190/api/orders -H "Content-Type: application/json" -d '{
  "orderId":"QB-API-0001","customerName":"Raghu","phone":"+91 98450 12345","restaurantId":"RST-2",
  "lines":[{"itemId":"B1","quantity":1},{"itemId":"B2","quantity":1}],
  "deliveryLocation":{"lat":12.9116,"lng":77.6474},"deliveryAddress":"HSR Layout Sector 2",
  "settings":{"restaurantAcceptSeconds":90}}'

curl http://localhost:5190/api/orders/QB-API-0001
curl -X POST "http://localhost:5190/api/orders/QB-API-0001/cancel?reason=changed%20my%20mind"
```

## Video series
See **[docs/EPISODES.md](docs/EPISODES.md)**.
