# Order Assistant

An AI agent for restaurant operations and finance teams. Ask about orders, payments, deliveries and aggregator payouts in plain English. It answers from the real order API, shows every check it made while it works, and finds orders where the money doesn't add up.

> **"Which orders from yesterday don't match their payments?"**
> ✓ Reconciling yesterday's orders
>
> Three of the four orders from yesterday (3 December) don't match their payments:
> - **Order 1034:** Cancelled, but AED 113 was captured and nothing refunded. **Refund AED 113 to the customer.**
> - **Order 1035:** Talabat took a 30% commission (AED 31.20) instead of the contracted 25% (AED 26.00). **Claim AED 5.20 back from Talabat.**
> - **Order 1036:** Checkout.com (test) captured AED 105 against a AED 123 order total. **Recover the AED 18 shortfall from the payment.**
>
> In total, AED 113 is owed to customers and AED 23.20 to the restaurant.
>
> <sub>1 tool call · 2.7 s · 932 tokens · under $0.01 (real output from Claude Haiku 5.5)</sub>

Built with **ASP.NET Core 10 (C#)**, **React + TypeScript**, and **Claude** through the official Anthropic C# SDK.

## What it shows

| | |
|---|---|
| **Agent loop with tool calling** | Claude chooses among 5 tools (JSON Schema), the backend runs them, and the loop repeats until Claude has an answer. Parallel tool calls, tool errors and thinking blocks are all handled correctly. |
| **Live agent steps** | Each tool call streams to the UI over server-sent events ("Checking payment for #1043 ✓"), followed by the answer with its token count, latency and cost. |
| **Deterministic money math** | Reconciliation runs in C#, not in the model. Claude only explains the results, so it can never get an addition wrong. |
| **Evals** | 15 real questions graded on which tools were called and which facts appear in the answer. They run against the live API locally and in CI. |
| **Production basics** | Per-IP rate limiting, SDK retries, refusal and `max_tokens` handling, prompt caching, input validation, cost logging, Docker, and CI. |

## How it works

```
React ──POST /api/chat/stream──▶ AssistantService (agent loop) ──▶ Claude (5 tool definitions)
  ▲   ◀── SSE: step, step, answer ──      │  ▲                          │
  │                                       │  └──── tool results ◀───────┘ "call reconcile_orders(yesterday)"
  │                                       ▼
  │                               OrderTools ──▶ IOrderStore (orders, payments, deliveries, payouts)
  │                                          └─▶ Reconciler (deterministic rules)
  └── GET /api/orders, /api/reconciliation (same data as plain REST)
```

1. The browser posts the conversation to `/api/chat/stream`.
2. `AssistantService` sends it to Claude with five tools: `get_order`, `search_orders`, `get_payment`, `get_delivery_status` and `reconcile_orders`.
3. For each tool Claude asks for, `OrderTools` runs it and a `step` event goes to the browser. All results go back to Claude in one message.
4. This repeats (up to 8 rounds) until Claude answers. The answer event includes the tools used, tokens, latency and estimated cost.

### Design decisions

- **The model sits behind `IChatModel`.** `ClaudeChatModel` maps to the Anthropic SDK. Tests use a scripted fake, so the agent loop is tested without network calls or cost.
- **Thinking blocks are kept.** Claude's reasoning blocks (with their signatures) go back with each tool call, as the API requires.
- **Stop reasons are handled.** On `refusal`, the agent politely declines. On `max_tokens`, a half-written tool call is never run.
- **Tools never throw at the model.** Bad input or an unknown order returns `{ "error": … }` with `is_error: true`, so Claude can say "I couldn't find that order".
- **Guardrails.** The system prompt requires facts to come from tools and limits the agent to this business. Request size, conversation length and roles are validated, and only `user`/`assistant` turns are accepted (no injected `system` turns). The tool loop is capped, and `/api/chat*` is rate limited per IP.
- **Cheap by default.** Claude Haiku 5.5 at `low` effort, with the system prompt cached. A typical question costs well under a tenth of a cent. Model, effort and prices are set in `appsettings.json`.

## Reconciliation (v2, started)

`Reconciler` checks each order against its payment and, for Talabat/Deliveroo orders, against the aggregator payout:

| Issue | Rule | Who is owed |
|---|---|---|
| `CaptureMismatch` | Gateway captured ≠ order total | Restaurant if short, customer if over |
| `MissingRefund` | Cancelled/rejected but captured > refunded | Customer |
| `UnpaidDelivery` | Delivered but payment pending/authorized/failed | Restaurant |
| `MissingPayment` | No payment record | Restaurant |
| `PayoutGrossMismatch` | Aggregator gross ≠ order total | Either |
| `CommissionMismatch` | Commission ≠ contract rate × gross | Restaurant if overcharged |

Legitimate cases are not flagged: partial refunds with a recorded reason, failed payments on orders that never shipped, and cash still to collect on orders out for delivery. Each case has a test.

REST: `GET /api/reconciliation?date=YYYY-MM-DD` (or no date for all orders), `GET /api/orders/{id}/payout`.

## Sample data

Thirteen made-up orders for two invented restaurants (Saffron Grill and Bao Street) across the website, the app, Talabat and Deliveroo. Today's orders always sit just before the current time, so the demo looks live whenever it's opened. Yesterday has three planted mismatches (1034, 1035, 1036) for reconciliation.

## Run it locally

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download), Node.js 20+, and an Anthropic API key from [console.anthropic.com](https://console.anthropic.com).

```bash
# 1. Store your API key (kept outside the repo by user-secrets)
dotnet user-secrets set "Claude:ApiKey" "sk-ant-..." --project src/OrderAssistant.Api

# 2. Start the API on http://localhost:5045
dotnet run --project src/OrderAssistant.Api

# 3. In a second terminal, start the React app on http://localhost:5173
cd web && npm install && npm run dev
```

To serve everything from one site, run `npm run build` in `web/`. It builds into the API's `wwwroot`, and the API then serves the app at http://localhost:5045.

### Tests and evals

```bash
dotnet test                                   # 55 unit + HTTP tests, no API key needed
dotnet run --project evals/OrderAssistant.Evals          # 15 live eval cases against Claude
dotnet run --project evals/OrderAssistant.Evals -- recon # only the reconciliation cases
EVAL_MODEL=claude-sonnet-5-5 dotnet run --project evals/OrderAssistant.Evals  # compare models
```

The eval runner prints pass/fail, tools called, latency and cost for each case, and writes `eval-report.json`. Latest run: **15/15 passed** on Claude Haiku 5.5, mean latency 2.3 s, total cost $0.003. In CI it runs on every push to `main` once `ANTHROPIC_API_KEY` is added as a repository secret.

### Docker

```bash
docker build -t order-assistant .
docker run -p 8080:8080 -e Claude__ApiKey=sk-ant-... order-assistant
```

## Project layout

```
src/OrderAssistant.Api
  Ai/              IChatModel, ClaudeChatModel (Anthropic SDK), AssistantService (agent loop + events)
  Tools/           OrderTools: tool definitions (JSON Schema), execution, step labels
  Reconciliation/  Reconciler: deterministic order/payment/payout matching
  Data/            IOrderStore, in-memory store, sample data
  Domain/          Order, Payment, Delivery, AggregatorPayout, ReconciliationIssue
  Endpoints/       REST, chat and SSE endpoints, validation
tests/OrderAssistant.Tests   xUnit: tools, reconciler, agent loop, SDK mapping, HTTP endpoints
evals/OrderAssistant.Evals   Live eval runner + cases.json
web/                         React + TypeScript (Vite) chat UI
```

## Roadmap

- **v2: reconciliation.** Started: rules engine, tool, REST endpoint and UI summary card. Next: import real gateway settlement files and aggregator payout CSVs, match on amounts and dates (not only order IDs), and add a reconciliation dashboard with a "mark resolved" workflow.
- Swap the in-memory store for PostgreSQL or SQL Server with EF Core.
- Authentication and multi-tenant restaurants before a public launch.
- Deploy: the container to Azure Container Apps or Fly.io, with the key in a secret store.
