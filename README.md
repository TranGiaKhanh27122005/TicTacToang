# TicTacToang.NET

TicTacToang.NET is a .NET/C# web game platform for five-in-a-row matches with player rooms, match history, admin management, and SQLite persistence.

## Production security defaults

Production deployment does not seed demo accounts. JWTs are invalidated server-side after logout, password change, account deactivation, or role changes through a session-version check. Login, registration, room creation, room chat, Copilot questions, and Copilot refreshes are rate-limited. The unused real-time hub is intentionally not exposed until authenticated room-membership authorization is implemented.

New and changed passwords must be 12-128 characters and include upper-case, lower-case, a number, and a symbol. Existing local demo credentials are preserved only so older seeded development data can still be used; change them before any non-demo deployment.

## Free Vietnamese AI with Ollama

For local, no-token analytics planning in Vietnamese, install Ollama and download the default model:

```powershell
winget install Ollama.Ollama
ollama pull qwen3:4b
ollama serve
```

Development configuration enables `Ollama:Enabled=true` and uses `qwen3:4b` at `http://localhost:11434`. The model creates only the constrained analytics JSON plan; it has no database connection, SQL tool, or tenant data. If Ollama is unavailable, the application safely falls back to the deterministic parser. Use `qwen3:8b` on a machine with more RAM by setting `Ollama__Model=qwen3:8b`.

## Site Activeness

Analytics Copilot now contains a **Site Activeness** table with daily unique visitors and visits. Analysts and Managers see only their tenant; Admins see the global aggregate. The `SiteActivityDaily` table is seeded with reproducible, synthetic daily aggregates for the latest 12 months on first use. It is demo analytics data, not production browser telemetry.

## Tech Stack

- ASP.NET Core
- Blazor Server
- EF Core with PostgreSQL deployment support and SQLite local fallback
- SignalR
- Clean Architecture style project layout
- Domain-focused game rules and tests
- Suspicious match detection and AI performance analytics
- AI-assisted move review with deterministic scoring, structured LLM narration, and persistent audit records
- Membership revenue ledger, six-month revenue forecast, and human-review-only fair-play flags
- Two-tenant foundation: Arena Vietnam and Arena Singapore, persisted per account and included in API JWT claims

## Run

```powershell
dotnet run --project src\TicTacToang.Web --urls http://localhost:5098
```

Open:

```text
http://localhost:5098
```

## Analytics Demo Data

To create completed human-vs-human 10x10 draw matches until the local database contains at least 10,000 saved moves, run:

```powershell
dotnet run --project src\TicTacToang.Web -- --seed-analytics
```

The generator randomly selects active non-admin accounts and randomizes their legal moves. It uses a draw-safe board pattern, so each generated match completes with 100 moves and no five-in-a-row winner. It also maintains ten completed AI (Hard) versus AI (Hard) matches. Hard bots use depth-limited Minimax with alpha-beta pruning and a nearby-move candidate set. Existing data is preserved; the local SQLite database remains ignored by Git. Demo seeding is controlled by `Seed__DemoData`; it is enabled for local development only and disabled in the Render/Docker production configuration.

To seed the business-analytics account volume separately, run:

```powershell
dotnet run --project src\TicTacToang.Web -- --seed-business-data
```

This command is idempotent. It creates 5,000 synthetic accounts named `analytics-player-00001` through `analytics-player-05000`; exactly 2,575 (51.5%) have active Premium access. It also distributes the complete membership ledger across January-December with a deterministic, gradually increasing monthly transaction volume. The generated-account password is `Demo@1234`.

## AI Move Review

During an active match, the player whose turn it is can select **Analyze move**. The server rebuilds the board from saved moves, ranks legal candidate squares with a deterministic five-in-a-row heuristic, and saves an audit record containing the board hash and recommendation.

The app works without an AI key: it displays the deterministic explanation. To enable a real OpenAI-generated Vietnamese explanation, set the key in the same PowerShell session before starting the web project:

```powershell
$env:OpenAI__ApiKey = "your_api_key_here"
$env:OpenAI__Model = "gpt-4o-mini"
dotnet run --project src\TicTacToang.Web --urls http://localhost:5098
```

Never put the key in `appsettings.json` or commit it. Copy the variable names from `.env.example`; the application reads environment variables directly.

## Membership Revenue And Fair Play Review

Every sandbox membership activation creates a persisted `$4.99` membership transaction. This is a payment simulation, not a real PayPal capture or webhook integration. Administrators can open **Management Console** to view gross revenue, refunds, monthly net revenue, and a next-month forecast. The baseline forecast is deterministic; when `OpenAI__ApiKey` is configured, the system also generates a structured Vietnamese management explanation.

The Fair Play Scanner only evaluates completed human-vs-human matches. It flags players whose win rate and average time per move cross a documented review threshold. A flag is **not** a verdict and never changes account status, bans a player, or applies a sanction automatically; an operator must inspect the replay and context.

## Test Accounts

| Type | Username | Password |
| --- | --- | --- |
| Admin | `admin` | `Admin@1234` |
| Premium player | `playera` | `PlayerA@123` |
| Normal player | `playerb` | `PlayerB@123` |
| Arena Vietnam manager | `manager-vn` | `Demo@1234` |
| Arena Vietnam analyst | `analyst-vn` | `Demo@1234` |
| Arena Singapore manager | `manager-sg` | `Demo@1234` |
| Arena Singapore analyst | `analyst-sg` | `Demo@1234` |

Additional seeded demo users use `Demo@1234`.

## Tenants

Every account is assigned to one active tenant. The current tenants are `Arena Vietnam` and `Arena Singapore`; existing accounts are backfilled by country, with Vietnam assigned to Arena Vietnam and all other countries assigned to Arena Singapore. The API includes the authenticated tenant in the `tenant_id` JWT claim. Admin accounts retain their existing cross-tenant administrative role.

`Analyst` is the tenant-scoped read role intended for the Analytics Copilot. `Manager` is the tenant-scoped business-management role and includes analytics access. `Admin` remains the global role.

## KPI Dictionary And Role Access

Open **KPI Dictionary** from the main-menu quick actions, or visit `/analytics-catalog`. It shows only the KPIs and question examples approved for the signed-in role. The API independently checks every requested KPI and scope, so changing a browser request cannot access another tenant's data.

| Role | May view / ask | Maximum scope |
| --- | --- | --- |
| Player | Own completed-match count and win rate | Own account |
| Moderator | Own KPIs plus fair-play review signals | Tenant |
| Analyst | Membership gross/refund/net revenue, Premium members/conversion, completed-match usage | Tenant |
| Manager | Analyst KPIs plus revenue forecast and fair-play review signals | Tenant |
| Admin | Every KPI, cross-tenant revenue comparison, forecasts, and fair-play signals | Global |

The approved KPIs declare their formula, unit, source tables, eligible roles, and Vietnamese example questions. For an API client, call `GET /api/analytics/kpis`, then submit a proposed metric and `Own`, `Tenant`, or `Global` scope to `POST /api/analytics/plans/validate`. This policy endpoint is intended to be called after an LLM produces a structured analytics plan and before any analytics query is executed.

### LLM Cost Guard

Authorization and data-scope validation run before an LLM narrator is invoked. The REST admin revenue and fair-play endpoints require the `AdminOnly` policy before their handlers execute; move analysis checks that the requester is a participant in an active match and is entitled to the current turn before narration. The Blazor management page also returns before loading insights for a non-admin session. The test suite includes a counter-based regression test that verifies an unauthorized move-analysis request results in zero narrator calls.

## Analytics Copilot

### Analytics query audit trail

Every Analytics Copilot request is recorded in the application's existing database table `AnalyticsQueryAudits`; no separate database is required. The audit trail stores the requesting account, tenant, role, a SHA-256 hash of the normalized question, validated structured plan, provider, outcome, cache status, duration, returned row count, and timestamp. It deliberately does not store the raw question, API keys, or generated secrets. This provides operational traceability while keeping the Copilot read-only and tenant-scoped.

`/analytics-copilot` presents membership revenue for the latest five calendar months by default. Users can filter any bounded month range in the latest 12 months; charts remain chronological while the ledger can be sorted by net revenue. `Analyst` and `Manager` see only their own Arena; `Admin` sees every active Arena. Results are cached in the server for 20 minutes, separated by role, tenant scope, and calendar range; the **Refresh** button bypasses that cache and re-reads the database.

Manual refresh is rate-limited to five requests per account per minute. The same rules are exposed through `GET /api/analytics/copilot/revenue` and `POST /api/analytics/copilot/revenue/refresh`; both derive the actor and tenant from the authenticated JWT, never from client-provided IDs.

### Structured-Plan Chat Flow

The **Ask Analytics Copilot** panel accepts natural-language revenue questions. Its flow is: authenticated role guard -> question rate limit (10 per account per minute) -> scoped database-cache lookup -> structured plan -> deterministic risk policy -> conditional AI reviewer only for ambiguous/high-impact plans -> KPI/scope validation -> safe server-side aggregate query -> cached answer. The LLM is used only to emit a constrained JSON plan or review it; neither model can execute SQL or choose a tenant outside the server policy. Set `AnalyticsCopilot__EnableConditionalReviewer=false` to disable the optional second model call.

The currently executable chat KPIs are `gross_revenue`, `refund_amount`, and `net_revenue`, all over the latest five calendar months. An Analyst/Manager can query only the assigned tenant. An Admin who omits scope receives a clarification question; replying with `Arena của tôi`/`tenant hiện tại` selects tenant scope and `toàn hệ thống` selects global scope. Clarification is resolved from server templates without a second LLM call.

Before cache or LLM planning, the server rejects data mutations, secret/prompt-bypass attempts, unbounded dumps, requests for another named tenant, and requests outside approved membership-management analytics. Even an Admin can request only the approved global aggregate through chat, not browse a specific other tenant.

Answered questions are persisted in the `AnalyticsCopilotCache` database table for 20 minutes. Cache keys include role, tenant/global scope, calendar month, and a normalized question hash. This prevents repeated database and LLM work while ensuring cached results cannot cross tenant boundaries. Configure `OpenAI__ApiKey` to use structured OpenAI planning; without it, the deterministic Vietnamese parser supports the same approved revenue questions.

The production-safe prompt and its no-SQL contract are documented in [docs/ANALYTICS_COPILOT_PROMPT_TEMPLATE.md](docs/ANALYTICS_COPILOT_PROMPT_TEMPLATE.md).

## Test

```powershell
dotnet build TicTacToang.sln -m:1
dotnet run --project tests\TicTacToang.Domain.Specs
```

## API Security

The REST API derives the acting player from the JWT `NameIdentifier` claim and checks ownership before profile, game, room, and social mutations. Set a strong `Jwt__Key` and configure `Cors__AllowedOrigins__0` to the exact frontend origin before running the API outside Development.

## Documentation

See [USER_GUIDE.md](USER_GUIDE.md) for full run, stop, testing, admin, and database instructions.

See [DEPLOYMENT.md](DEPLOYMENT.md) for Docker and hosting instructions.
