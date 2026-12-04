# Order Assistant

An AI agent for restaurant operations and finance teams. Ask about orders, payments, deliveries and aggregator payouts in plain English. It answers from the real order API, shows every check it made while it works, and finds orders where the money doesn't add up.

**Live demo: [order-assistant-b5ij.onrender.com](https://order-assistant-b5ij.onrender.com)** (made-up sample data; on the free plan the first visit can take about a minute to wake up)

![Order Assistant answering a reconciliation question](docs/screenshot.jpg)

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

Built with **ASP.NET Core 10 (C#)**, **PostgreSQL** (EF Core), **React + TypeScript**, and **Claude** through the official Anthropic C# SDK.

## What it shows

| | |
|---|---|
| **Agent loop with tool calling** | Claude chooses among 5 tools (JSON Schema), the backend runs them, and the loop repeats until Claude has an answer. Parallel tool calls, tool errors and thinking blocks are all handled correctly. |
| **Live agent steps** | Each tool call streams to the UI over server-sent events ("Checking payment for #1043 ✓"), followed by the answer with its token count, latency and cost. |
| **Deterministic money math** | Reconciliation runs in C#, not in the model. Claude only explains the results, so it can never get an addition wrong. |
| **Evals** | 15 real questions graded on which tools were called and which facts appear in the answer. They run against the live API locally and in CI. |
| **Real database** | PostgreSQL with EF Core migrations, exact `numeric` money columns, and integration tests on a real Postgres (Testcontainers locally, a service container in CI). |
| **Production basics** | Per-IP rate limiting, SDK retries, refusal and `max_tokens` handling, prompt caching, input validation, cost logging, Docker, and CI. |

## How it works

```
React ──POST /api/chat/stream──▶ AssistantService (agent loop) ──▶ Claude (5 tool definitions)
  ▲   ◀── SSE: step, step, answer ──      │  ▲                          │
  │                                       │  └──── tool results ◀───────┘ "call reconcile_orders(yesterday)"
  │                                       ▼
  │                               OrderTools ──▶ IOrderStore ──▶ PostgresOrderStore ──▶ PostgreSQL
  │                                          │            (or InMemoryOrderStore when no database is configured)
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

## Database

The app reads its data through `IOrderStore`, which has two implementations:

- **`PostgresOrderStore`** is used when the connection string `ConnectionStrings:Orders` is set. It uses EF Core with the Npgsql provider.
- **`InMemoryOrderStore`** is used when no connection string is set. The unit tests and evals use it, so they need no database.

Both stores behave the same way: `#1042` and `order 1042` both find order 1042, the search filters match the same orders, and results come back in time order. The integration tests check this by running the same lookups and searches against both stores and comparing the results.

**Schema.** Seven tables: `orders`, `order_items`, `payments`, `refunds`, `deliveries`, `delivery_events` and `payouts`. Money columns are `numeric` (exact decimals, never float), and a check constraint allows at most 2 decimal places. Times are `timestamptz`. The app applies the EF Core migrations in `Data/Postgres/Migrations` on startup. To see the SQL:

```bash
dotnet tool restore
dotnet ef migrations script --project src/OrderAssistant.Api
```

**Sample data seeding.** In Development, the app loads the sample data into an empty database on startup. The `Database:Seed` setting controls this: `IfEmpty` (the default in `appsettings.Development.json`), `Reset` or `Off`. Outside Development it never seeds. The sample times are relative to the moment of seeding, so after midnight in Dubai, "yesterday" moves on. To re-seed with fresh dates:

```bash
dotnet run --project src/OrderAssistant.Api -- --Database:Seed=Reset   # local run
SEED=Reset docker compose up -d app                                    # Docker Compose
docker compose down -v                                                 # or delete the data volume entirely
```

**Versions.** PostgreSQL 18.7 (`postgres:18.7-alpine`), Npgsql.EntityFrameworkCore.PostgreSQL 10.0.4 (the release line for .NET 10; 11.x needs .NET 11), and Testcontainers.PostgreSql 4.17.0.

## Sample data

Thirteen made-up orders for two invented restaurants (Saffron Grill and Bao Street) across the website, the app, Talabat and Deliveroo. Today's orders always sit just before the current time, so the demo looks live whenever it's opened. Yesterday has three planted mismatches (1034, 1035, 1036) for reconciliation.

## Run it locally

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download), Node.js 20+, Docker (for PostgreSQL), and an Anthropic API key from [console.anthropic.com](https://console.anthropic.com).

```bash
# 1. Store your API key (kept outside the repo by user-secrets)
dotnet user-secrets set "Claude:ApiKey" "sk-ant-..." --project src/OrderAssistant.Api

# 2. Start PostgreSQL and point the app at it (local-only password from docker-compose.yml)
docker compose up -d postgres
dotnet user-secrets set "ConnectionStrings:Orders" "Host=localhost;Port=5432;Database=orders;Username=orders;Password=orders_local_only" --project src/OrderAssistant.Api

# 3. Start the API on http://localhost:5045 (creates the tables and loads the sample data)
dotnet run --project src/OrderAssistant.Api

# 4. In a second terminal, start the React app on http://localhost:5173
cd web && npm install && npm run dev
```

Skip step 2 to run on the in-memory sample data without a database.

To serve everything from one site, run `npm run build` in `web/`. It builds into the API's `wwwroot`, and the API then serves the app at http://localhost:5045.

### Tests and evals

```bash
dotnet test                                   # 55 unit + HTTP tests and 31 PostgreSQL integration tests (needs Docker)
dotnet test --filter "Category!=Integration"  # only the 55 fast tests, no Docker needed
dotnet run --project evals/OrderAssistant.Evals          # 15 live eval cases against Claude
dotnet run --project evals/OrderAssistant.Evals -- recon # only the reconciliation cases
EVAL_MODEL=claude-sonnet-5-5 dotnet run --project evals/OrderAssistant.Evals  # compare models
```

The eval runner prints pass/fail, tools called, latency and cost for each case, and writes `eval-report.json`. Latest run: **15/15 passed** on Claude Haiku 5.5, mean latency 2.3 s, total cost $0.003. In CI it runs on every push to `main` once `ANTHROPIC_API_KEY` is added as a repository secret.

The integration tests start a throwaway PostgreSQL container with Testcontainers. In CI they use a `postgres` service container instead, through the `ORDERS_TEST_CONNECTION` environment variable.

### Docker Compose

Runs PostgreSQL and the app together, at http://localhost:8080:

```bash
ANTHROPIC_API_KEY=sk-ant-... docker compose up --build
```

The database is kept in the `pgdata` volume between runs. `docker compose down -v` deletes it.

To run only the app image (on the in-memory data):

```bash
docker build -t order-assistant .
docker run -p 8080:8080 -e Claude__ApiKey=sk-ant-... order-assistant
```

### Deploy a public demo (Render)

`render.yaml` is a [Render Blueprint](https://render.com/docs/infrastructure-as-code) that creates the app (from the Dockerfile) and a PostgreSQL database:

1. In the Render dashboard choose **New > Blueprint** and pick this repository.
2. Paste your Anthropic API key when Render asks for `ANTHROPIC_API_KEY`.
3. Render builds and deploys the app. Every push to `main` deploys again.

The demo setup:
- **Fresh data:** it reloads the sample data once a day (`Database:Seed=Daily`), so "yesterday" always has the planted mismatches.
- **Rate limits:** each visitor gets 10 questions a minute, read from the `X-Forwarded-For` header Render adds.
- **Spending cap:** at most 300 questions a day across all visitors (`RateLimit:ChatPerDay`). Also set a monthly spend limit in the Anthropic console.
- **Free-plan limits:** the app sleeps after 15 idle minutes, and the first visit after that takes about a minute. The free database expires after 30 days unless you upgrade it.

## Project layout

```
src/OrderAssistant.Api
  Ai/              IChatModel, ClaudeChatModel (Anthropic SDK), AssistantService (agent loop + events)
  Tools/           OrderTools: tool definitions (JSON Schema), execution, step labels
  Reconciliation/  Reconciler: deterministic order/payment/payout matching
  Data/            IOrderStore, in-memory store, sample data
  Data/Postgres/   EF Core DbContext, PostgresOrderStore, migrations, seeder
  Domain/          Order, Payment, Delivery, AggregatorPayout, ReconciliationIssue
  Endpoints/       REST, chat and SSE endpoints, validation
tests/OrderAssistant.Tests   xUnit: tools, reconciler, agent loop, SDK mapping, HTTP endpoints, PostgreSQL store
evals/OrderAssistant.Evals   Live eval runner + cases.json
web/                         React + TypeScript (Vite) chat UI
docker-compose.yml           PostgreSQL + app for local runs
render.yaml                  Render Blueprint for the public demo
```

## Roadmap

- **v2: reconciliation.** Started: rules engine, tool, REST endpoint and UI summary card. Next: import real gateway settlement files and aggregator payout CSVs, match on amounts and dates (not only order IDs), and add a reconciliation dashboard with a "mark resolved" workflow.
- Authentication and multi-tenant restaurants before a public launch.
- Deploy: a public demo on Render (`render.yaml`). Later, Azure Container Apps with the key in Key Vault.
