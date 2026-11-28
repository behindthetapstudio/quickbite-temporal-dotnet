# Video series: "Durable .NET with Temporal: build QuickBite"

**Project:** QuickBite, a realtime food-delivery platform (customer, restaurant, rider).
**Stack (all .NET):** .NET 10, C# 14, ASP.NET Core minimal APIs, Blazor Interactive Server (realtime over SignalR), Generic Host worker, Temporal .NET SDK 1.22, xUnit + Temporal test environment.
**Audience:** .NET developers who know async/await and DI but haven't used Temporal.
**Format:** 12 episodes of 12–22 min. Each episode ends on a git tag (`ep01` … `ep11`).

## Why food delivery teaches Temporal well

Everyone has ordered food, so nobody needs the domain explained. Under the hood it's a long-running process that waits on three parties and fails in many ways:

| Real-world problem | Without Temporal | Temporal feature shown |
|---|---|---|
| Payment gateway times out | Retry loops, Polly, dead-letter queues | Activity **retry policies** |
| Gateway says "bad request" (4xx) | Mixed in with retryable errors | **Non-retryable** `ApplicationFailureException` |
| Customer pays, closes the tab, webhook is late | Orphan payments, support tickets | Signal from webhook **+** polling reconciliation |
| Duplicate webhooks, double refunds | Dedup tables | Idempotent signal handling + idempotent refund activity |
| Restaurant has 60s to accept | Cron jobs polling a `status` column | Durable **timers** + `WaitConditionAsync` |
| Kitchen running late | Another scheduler + alerting | Timer → escalation activity |
| Rider taps Accept | Race conditions, double-accepts | **Updates** with **validators** |
| Wrong delivery OTP | Validation spread across services | Validator rejects, nothing written to history |
| Customer cancels | Scattered rollback code | **Saga / compensation** |
| Server crashes or redeploys mid-order | State lost, stuck orders | **Durable execution** and replay |
| "Where's my food?" | Extra read-model tables | **Queries** + visibility API |
| Feedback request hours later | Scheduler infrastructure | `Workflow.DelayAsync` |

---

## Ep 0 · Trailer (2–3 min): "Your server crashed mid-order. Where's the biryani?"
- Cold open: place an order, kill the worker, mark the food ready, restart the worker, and the order continues.
- The pain without Temporal: queues, cron jobs, status columns, retries everywhere.
- Tour of the 4 screens + Temporal UI. Who the series is for.

## Ep 1 · Install & setup (12 min)
- .NET 10 SDK, VS 2026 / VS Code + C# Dev Kit, Temporal CLI (`docs/SETUP.md`).
- `temporal server start-dev --db-filename quickbite.db`, then a tour of the Web UI.
- Mental model in one diagram: **Client → Temporal Server → Worker**. The server stores history; your code runs in *your* worker.
- **Checkpoint `ep01`.**

## Ep 2 · Hello Temporal: first workflow & activity (15 min)
- Create the solution (SETUP §6).
- A tiny `HelloOrderWorkflow` + `SayHello` activity, started from the CLI:
  `temporal workflow start --type HelloOrderWorkflow --task-queue quickbite-orders --input '"Raghu"'`
- Read the event history line by line.
- **Key idea:** workflow code = orchestration (deterministic). Activity code = side effects.
- **Checkpoint `ep02`.**

## Ep 3 · Domain model & solution structure (14 min)
- `Models.cs`: `FoodOrder`, `OrderStage`, `OrderStatus`, restaurants, menus, riders.
- Why `QuickBite.Core` holds workflows and activities, and why activities depend on interfaces.
- Worker host: `AddHostedTemporalWorker(...).AddScopedActivities<...>().AddWorkflow<...>()`.
- **Checkpoint `ep03`.**

## Ep 4 · Activities, retries & failures (18 min)
- `PriceOrderAsync`: why pricing is an activity, not workflow code.
- `CreatePaymentOrderAsync` with simulated timeouts (attempts 1–2 fail). `RetryPolicy` explained: initial interval, backoff, max attempts.
- Retryable vs non-retryable: 5xx/429/timeouts are retried; 4xx becomes `GatewayRejected` and fails fast.
- **Checkpoint `ep04`.**

## Ep 5 · Payments deep dive: how a payment gateway works + Razorpay (22 min) ⭐ NEW
*Based on `docs/PAYMENTS.md`.*
- Whiteboard: gateway order → checkout → authorise → capture → webhook → refund → settlement. The two signatures (checkout vs webhook).
- Razorpay Test Mode setup: API keys, `dotnet user-secrets`, test UPI `success@razorpay`, test cards.
- Code walk: `RazorpayGateway` (plain `HttpClient` against the REST API), `PaymentSignatures` (HMAC-SHA256 by hand), `payments.js` (the only JS: Razorpay Checkout), `/webhooks/razorpay`.
- The Temporal pattern: `WaitForPaymentAsync` = signal (callback **or** webhook) + timed polling + server-side verification + payment window timer.
- Demos: pay normally; close the tab and let **polling** rescue it; webhook via Dev Tunnels; failed UPI then retry; kill the worker mid-payment.
- **Checkpoint `ep05`.**

## Ep 6 · Timers & signals: the restaurant and the kitchen (18 min) ⭐
- `WaitConditionAsync(..., 60s)`: accept or auto-reject with a refund.
- Signals: `RejectOrderAsync`, `MarkFoodReadyAsync`.
- Kitchen SLA timer → `EscalateSlowKitchenAsync` → keep waiting.
- Determinism rules: `DateTime.Now`, `Task.Delay` and `Random` are banned in workflows. What to use instead.
- **Checkpoint `ep06`.**

## Ep 7 · Updates & validators: rider dispatch and OTP (20 min) ⭐
- Signal vs Update vs Query, compared in a table.
- Dispatch loop: nearest rider → reserve → offer → timeout → next rider.
- `AcceptDeliveryAsync` + validator; the race and why `offeredRider = null` comes **before** the next `await`.
- OTP from `Workflow.Random` (deterministic on replay); `ConfirmDeliveryAsync` validator rejects a wrong OTP.
- **Checkpoint `ep07`.**

## Ep 8 · Realtime Blazor UI: queries + live events (20 min)
- `[WorkflowQuery] GetStatus()` as the single source of truth.
- Worker → `POST /internal/events` → `LiveEventBus` → components re-query and re-render over SignalR.
- Restaurant, rider and ops screens built on `ListWorkflowsAsync`, with no database of our own.
- Best-effort activity for UI pushes: the order never blocks on the UI.
- **Checkpoint `ep08`.**

## Ep 9 · Saga: cancellation & compensation (15 min)
- `CancelAsync` update + validator (no cancelling once the food is picked up).
- `CompensateAsync`: release the rider, tell the restaurant, then **refund** through Razorpay: full refund, or delivery fee only if the food was cooked. Show the partial refund in the Razorpay dashboard.
- **Checkpoint `ep09`.**

## Ep 10 · The durability demo + testing (20 min) ⭐
- **Chaos session:** kill the worker while waiting for the restaurant, during dispatch, and during the feedback sleep. Kill the *web app* too, and the workflow keeps going.
- Replay explained using the event history.
- Unit tests: `WorkflowEnvironment.StartTimeSkippingAsync()` tests hours of timers in milliseconds; mock activities.
- Replay test with `WorkflowReplayer` against an exported history.
- **Checkpoint `ep10`.**

## Ep 11 · Production readiness (18 min)
- Versioning a running workflow: `Workflow.Patched("surge-delivery-fee")`.
- Schedules: a nightly **payment reconciliation** workflow (our orders vs Razorpay payments) and a restaurant payout report.
- Going live with Razorpay: KYC, live keys in Azure Key Vault, HTTPS webhooks.
- Parallel work: start rider search *while* the kitchen cooks (`Workflow.WhenAllAsync`).
- Observability with `Temporalio.Extensions.OpenTelemetry`; self-hosted vs Temporal Cloud; scaling workers.
- Recap + next steps (.NET MAUI mobile app over the same REST API).
- **Checkpoint `ep11`.**

---

## Recording checklist (each episode)
1. Start from the previous tag (e.g. `git checkout ep04` before recording Ep 5).
2. Font size 18+ in the IDE and terminal, browser zoom 125%.
3. Layout: IDE left; customer, restaurant and rider windows right; Temporal UI in a tab.
4. Shorten timers in "Demo settings" (restaurant 30s, rider 20s, feedback 30s).
5. End every episode on the event history: that's the "aha" moment.
