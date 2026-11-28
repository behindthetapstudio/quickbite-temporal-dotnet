# Payments in QuickBite: how a payment gateway works, and how Temporal makes it reliable

QuickBite takes real payments through **Razorpay in Test Mode**: real API, real checkout, real webhooks, no real money.
A `Fake` provider is also included so the app runs before you have keys.

---

## Part 1: How an online payment actually works

```
 Customer        Your app (QuickBite)          Razorpay (gateway)        Banks / UPI / card network
    │                    │                             │                             │
    │  Place order ─────►│  1. Create order ──────────►│  order_ABC (Rs 205)         │
    │                    │◄──────────────── order_ABC ─│                             │
    │◄─ Checkout opens ──│  (order_id + public key)    │                             │
    │  Pays by UPI/card ─┼────────────────────────────►│  2. Authorise ─────────────►│
    │                    │                             │◄──────────── approved ──────│
    │                    │                             │  3. Capture (auto/manual)   │
    │◄── success ────────┼── payment_id + signature ───│                             │
    │                    │  4. Verify signature         │                             │
    │                    │◄──── 5. Webhook order.paid ─│  (server-to-server, signed) │
    │                    │  6. Refund (if cancelled) ──►│ ──────────────────────────►│
    │                    │                             │  7. Settlement to your bank (T+2 etc.)
```

| Term | Meaning |
|---|---|
| **Gateway order** | A record at Razorpay (`order_xxx`) for "Rs 205 for QuickBite order QB-…". The customer pays *against* it, which stops amount tampering. |
| **Authorise** | The bank approves and **reserves** the money. Nothing has moved yet. |
| **Capture** | You claim the reserved money. Razorpay can do it automatically (default) or you call the Capture API (manual capture). Uncaptured payments are refunded automatically. |
| **Refund** | Return captured money, in full or part. Takes the customer's bank a few days. |
| **Checkout signature** | HMAC-SHA256 of `order_id|payment_id` using your API secret. Proves the browser didn't invent a payment. |
| **Webhook** | Razorpay calls *your server* when something happens (e.g. `order.paid`). Signed with your webhook secret. More reliable than the browser, because the customer might close the tab. |
| **Idempotency** | Doing the same thing twice must not charge or refund twice. Networks fail *after* the gateway acted, so retries are guaranteed to happen. |
| **Reconciliation** | Periodically asking the gateway "what really happened?" and fixing your records. |
| **Settlement** | Razorpay pays the collected money (minus fees) into your bank account a few days later. |

### Why this is hard without Temporal
- The customer pays, **closes the browser**, and the webhook is delayed. Is the order paid or not?
- Your server **crashes after Razorpay refunded** but before you saved that. Do you refund again?
- The refund API returns a 500. When do you retry, how often, and for how long?
- The webhook arrives **twice**, or **before** the browser callback.

### How QuickBite handles each one (see `FoodOrderWorkflow.WaitForPaymentAsync`)
| Problem | Solution in code |
|---|---|
| Browser callback might never arrive | The workflow also listens for the **webhook**. Both send the same `PaymentReceived` signal. |
| Webhook might never arrive either | Every 20s with no signal, the workflow **polls** Razorpay (`FindPaidPaymentAsync`). That's reconciliation built in. |
| Duplicate webhook / callback | The signal handler ignores anything after the first notice, so duplicates are harmless. |
| Don't trust the browser | `VerifyAndCapturePaymentAsync` fetches the payment from Razorpay and checks the order id and amount. It captures if the account is on manual capture. |
| Retry storms on 5xx | Activity `RetryPolicy`: exponential backoff, max 10 attempts. |
| 4xx = bug or bad keys | Thrown as non-retryable `GatewayRejected`, so the workflow fails fast and visibly. |
| Double refund after a crash | `RefundAsync` reads `amount_refunded` first and refunds only the difference. |
| Customer never pays | Payment window timer (default 300s). The order expires and nothing is charged. |
| Cancel during payment | A payment that lands at the same moment is refunded automatically. |

Refund rules: restaurant rejects or no rider → **full refund**. Customer cancels before the restaurant accepts → **full refund**. Customer cancels after the restaurant accepts → **delivery fee refunded**, food cost kept.

---

## Part 2: Set up Razorpay Test Mode

1. Sign up at **https://dashboard.razorpay.com/signup** and switch the dashboard to **Test Mode** (toggle at the top).
2. **Account & Settings → API Keys → Generate Test Key.** Copy the **Key Id** (`rzp_test_…`) and **Key Secret**.
3. Store them with .NET **user-secrets** (kept outside the repo, never committed):

```bash
dotnet user-secrets set "Payments:Provider"    "Razorpay"        --project src/QuickBite.Worker
dotnet user-secrets set "Razorpay:KeyId"       "rzp_test_xxxxx"  --project src/QuickBite.Worker
dotnet user-secrets set "Razorpay:KeySecret"   "xxxxxxxxxxxx"    --project src/QuickBite.Worker

dotnet user-secrets set "Payments:Provider"    "Razorpay"        --project src/QuickBite.Web
dotnet user-secrets set "Razorpay:KeyId"       "rzp_test_xxxxx"  --project src/QuickBite.Web
dotnet user-secrets set "Razorpay:KeySecret"   "xxxxxxxxxxxx"    --project src/QuickBite.Web
dotnet user-secrets set "Razorpay:WebhookSecret" "any-long-random-string" --project src/QuickBite.Web
```
4. Restart the worker and web app. The worker logs `…with Razorpay payments`.

### Test payment details (Test Mode only)
- **UPI:** `success@razorpay` succeeds, `failure@razorpay` fails.
- **Cards:** Visa `4100 2800 0000 1007`, Mastercard `5500 6700 0000 1002`, RuPay `6527 6589 0000 1005`. Any CVV, any future expiry.
- **Netbanking / wallets:** pick any bank, then press *Success* or *Failure* on the mock page.

### Webhooks (optional; the app works without them thanks to polling)
Razorpay can't reach `localhost`, so expose the web app with **Microsoft Dev Tunnels**:
```bash
winget install Microsoft.devtunnel
devtunnel user login
devtunnel host -p 5190 --allow-anonymous      # prints https://xxxx-5190.inc1.devtunnels.ms
```
(In Visual Studio 2026 you can also use **Dev Tunnels** from the run-button drop-down.)

Then in Razorpay: **Account & Settings → Webhooks → Add new webhook**
- URL: `https://<your-tunnel>/webhooks/razorpay`
- Secret: the same value as `Razorpay:WebhookSecret`
- Active events: **order.paid**

### Demo ideas for the episode
1. Pay with `success@razorpay` and watch the timeline say *"confirmed via checkout callback"*.
2. Turn off the webhook and **close the checkout tab right after paying**. Within 20s the timeline says *"confirmed via polling the gateway"*.
3. Kill the worker, pay, then restart it. The payment is still picked up.
4. Pay with `failure@razorpay`, then retry with success inside the window.
5. Cancel after the restaurant accepts, then open the payment in the Razorpay dashboard and see the partial refund.

### Going live (outline for Ep 11)
Complete KYC in the Razorpay dashboard → generate **Live** keys → store them in Azure Key Vault (or similar), not user-secrets → HTTPS webhook URL → nightly reconciliation schedule comparing orders with Razorpay's settlement report.
