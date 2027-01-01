# OmniGate — Progress Log

## Current Status
- Next Phase: none
- Completed Phases: Phase 1, Phase 2, Phase 3, Phase 4, Phase 5, Phase 6

ALL_DONE

## Environment
- .NET SDK 10.0.203. All projects target `net10.0` (.NET 10 LTS; set in `Directory.Build.props`, warnings are errors). The containers use the `10.0-alpine` images.
- Packages are only raised where something requires it: `Microsoft.AspNetCore.Mvc.Testing` is on 10.0.16, because the 8.x test server cannot serve JSON on .NET 10 (`PipeWriter.UnflushedBytes`).
- EF Core 10.0.16, Npgsql provider 10.0.4. No migration was needed: EF Core 8 and 10 create identical schemas, and a database created by EF Core 8 is accepted as up to date.
- `dotnet-ef` 8.0.28 still works, with an "older than runtime" notice. To match: `dotnet tool update -g dotnet-ef --version 10.0.16`.
- On an empty database, `migrate` logs one `fail:` entry about a missing `__EFMigrationsHistory`. EF Core 10 looks for the table before creating it; the migration succeeds.
- Npgsql 10 tries GSS (Kerberos) encryption by default and logs an error on Alpine, which lacks the library. The connection string in `docker-compose.yml` therefore has `GSS Encryption Mode=Disable`.
- The directly referenced `Microsoft.Extensions.*` packages are still 8.x, while EF Core 10 raises the ones it needs to 10.0.16. The Worker therefore runs Hosting 8.x on 10.x abstractions. The tests do not cover this mix, because the test project resolves Hosting 10.x; it was checked with the Worker's container image.

| Service | Host port | Override variable | Dev credentials |
|---|---|---|---|
| Dashboard | 5081 in Docker, 5173 with `npm run dev` | `OMNIGATE_DASHBOARD_PORT` | admin key `dev-admin-key-for-local-use-only-0000` |
| API | 5080 | `OMNIGATE_API_PORT` in Docker, else `ASPNETCORE_URLS` | |
| PostgreSQL 16 | **5433** | `OMNIGATE_POSTGRES_PORT` | `omnigate` / `omnigate_dev`, db `omnigate` |
| Redis 7 | 6379 | `OMNIGATE_REDIS_PORT` | none |
| RabbitMQ 3 | 5672, UI 15672 | `OMNIGATE_RABBITMQ_PORT`, `OMNIGATE_RABBITMQ_UI_PORT` | `omnigate` / `omnigate_dev` |

PostgreSQL uses 5433 because another local project's container binds 5432.
Connect to `127.0.0.1`, not `localhost`: the ports bind to IPv4 only, and on Windows the refused IPv6 attempt adds 2 seconds to every new connection.

## Phase 1 — Solution Skeleton, Infra & Data Model (done)
- Solution with Domain, Application (empty until Phase 2), Infrastructure, Api, Worker and Tests projects.
- `docker-compose.yml` with healthchecks; ports bind to loopback only.
- Entities, `OmniGateDbContext`, and the `InitialCreate` migration.
- `ISecretProtector` (AES-256-GCM, versioned payload) and `IClientKeyService` (key generation and SHA-256 hashing).
- `GET /health` returns 200, or 503 when PostgreSQL is unreachable.
- 22 tests pass: 18 unit, 4 against real PostgreSQL via Testcontainers.

## Phase 2 — OpenAI-Compatible Proxy, MockProvider & SSE (done)
- `POST /v1/chat/completions` (JSON and SSE) and `GET /v1/models`, behind client key auth. All errors use the OpenAI error shape.
- Requests are forwarded as received except for `model`, so unknown OpenAI parameters pass through.
- `OpenAiCompatibleAdapter` serves OpenAI, Groq and Gemini. Bodies are relayed chunk by chunk, never held in full.
- Upstream 401/403 becomes a 502, so clients do not blame their own key and no credential fragment leaks. Unreachable is 502, timeout 504; other statuses pass through with `Retry-After`.
- `MockProvider` is deterministic. Faults: header `X-OmniGate-Mock-Fault: 429|500`, or a provider key whose name ends in `-429` / `-500`.
- `seed` command makes the model `mock-gpt` usable and prints a new client key on each run.
- 56 tests pass: 18 unit, 38 against real PostgreSQL. The HTTP adapter is tested against a local Kestrel upstream, not a real provider.

## Phase 3 — Redis Rate Limiter, Prompt Cache & Circuit Breaker (done)
- **Rate limiter:** sliding window per client key, as an atomic Lua script on Redis' clock. Covers every authenticated `/v1` request, cache hits included; rejected requests do not count. Returns 429 with `Retry-After`.
- **Prompt cache:** used when `temperature` is 0 or the request has `X-OmniGate-Cache: true`. The response header says `HIT` or `MISS`, and is absent when the request was not eligible. Only complete 200 JSON responses are stored, never streams or errors.
- **Cache key:** SHA-256 of model, messages *and all other parameters*. With model and messages alone, a request with `tools`, `response_format` or `max_tokens` would get the answer to a different request. Entries are shared between client keys.
- **Rotation:** weighted round-robin within the best-priority rule, then fallback rules. The counter lives in Redis.
- **Circuit breaker:** 429 or 5xx rests the key for the provider's `Retry-After`, else 30 s. Each key is tried at most once per request, up to `MaxAttempts`. If all attempts fail, the client gets the last failure; if every key is already resting, a 503 with `Retry-After` and no upstream call.
- **Redis outage:** the gateway keeps serving without limits, cache or cooldowns, and logs a warning. `/health` then reports `Degraded` with status 200.
- 81 tests pass: 18 unit, 63 against real PostgreSQL, most of them with real Redis too. Also checked by hand against the compose stack.

| Setting | Default |
|---|---|
| `PromptCache:Ttl` | `01:00:00` |
| `PromptCache:MaxResponseBytes` | 1 MiB; larger responses are not cached |
| `Failover:MaxAttempts` | 5 |
| `Failover:Cooldown` | `00:00:30` |
| `Failover:MaxCooldown` | `00:10:00`; caps the provider's `Retry-After` |

Redis keys: `omnigate:ratelimit:{clientKeyId}`, `omnigate:cache:{sha256}`, `omnigate:cooldown:{providerKeyId}` (value is the status code), `omnigate:rotation:{provider}`.

## Phase 4 — Async Telemetry, Worker & Admin API (done)

### Telemetry
- **Flow:** request → in-memory buffer (10,000 events) → background publisher → RabbitMQ queue `request-completed` → Worker → `request_logs`.
- **Never in the request path:** MassTransit's `Publish` hangs for as long as the broker is down, so requests only write to the buffer. During an outage events wait there; when it is full, new ones are dropped and counted in a warning.
- **Logged:** every authenticated `POST /v1/chat/completions`, including cache hits, rate-limited, failed and invalid requests. Not logged: 401s (they belong to no client) and `/v1/models`.
- **Status 499:** the client disconnected before the response was complete. An upstream that breaks off mid-stream is logged as 502 although the client saw 200.
- **Model** is null when the request was rejected before its body was read, which includes every rate-limited one (migration `AllowRequestLogWithoutModel`).
- **Tokens** come from the provider's `usage`. Streams only report it if the client sends `stream_options.include_usage`; cache hits have none.
- **Failover:** the log names the last key tried and the number of attempts. Keys that failed before it are not in the statistics, only in cooldown.

### Worker
- Retries a failed write 8 times with growing pauses, just under 4 minutes in total, then moves the event to the dead letter queue `request-completed_error`. Settings: `Telemetry:RetryLimit`, `Telemetry:MinRetryInterval`, `Telemetry:MaxRetryInterval`.
- To replay dead letters, move them back to `request-completed`. The header `MT-Fault-Message` holds the cause.
- The event id is the log's primary key, so a redelivered event is stored once.
- The API declares the queue as well, so events are kept even if no Worker has ever run.

### Admin API
- Every path under `/admin` needs the header `X-Admin-Key`, compared with `Admin:ApiKey`. That setting is **required at API startup**, at least 32 characters. Set `Admin__ApiKey` outside development.
- The development key is in `appsettings.Development.json`. The `seed` command neither creates nor prints an admin key.
- Errors are problem details (`application/problem+json`), not OpenAI errors. Enums are strings.

| Endpoint | Notes |
|---|---|
| `GET /admin/keys` | `{clientKeys, providerKeys}`; provider keys have `status` (`Active`, `Cooldown`, `Disabled`) and `cooldownSeconds` |
| `POST /admin/keys/client` | `{name, requestsPerMinute?, expiresAt?}` → `{key, clientKey}`; `key` is shown only here |
| `POST /admin/keys/provider` | `{name, provider, apiKey, baseUrl?, weight?}`; the secret is never returned |
| `PATCH /admin/keys/client/{id}` | `{isActive}` |
| `PATCH /admin/keys/provider/{id}` | `{isEnabled}` |
| `DELETE /admin/keys/{client or provider}/{id}` | past logs are kept |
| `GET /admin/routing-rules` | `{routingRules}`, by model and then priority (added in Phase 5) |
| `POST /admin/routing-rules` | `{model, provider, upstreamModel?, priority?, isEnabled?}`; 409 if the model already has a rule with that priority |
| `PATCH /admin/routing-rules/{id}` | any of the same fields; an empty `upstreamModel` removes the override |
| `DELETE /admin/routing-rules/{id}` | |
| `GET /admin/stats?hours=24` | totals, `cacheHitRate`, `errorRate` (0 to 1), `p95LatencyMs`, and `providers[].keys[]`; up to 720 hours |
| `GET /admin/logs?page=1&pageSize=50` | `{page, pageSize, total, items}`, newest first; filters `model`, `provider`, `providerKeyId`, `clientKeyId`, `statusCode`, `cacheHit`, `errorsOnly` |

- Errors are all statuses from 400 except 499. Rates and the overall P95 cover every logged request, including cache hits and rejections; the P95 per key covers provider calls only.
- 130 tests pass: 18 unit, the rest against real PostgreSQL, Redis and RabbitMQ. Also checked by hand with the real API and Worker on the compose stack: a request shows up in `/admin/logs` after about 20 ms.

## Phase 5 — Ops Dashboard, Examples & Containers (done)
- **Routing rules:** CRUD under `/admin/routing-rules` (table above). A provider key plus a rule, both created through the Admin API, now serve a model with the next request.
- **Dashboard** (`dashboard/`, Vite, React 19, Tailwind 4, no other runtime dependency): Overview, Keys & Routing, Request Logs. Polls every 2 to 5 seconds; older log pages are not live.
- **Admin key:** typed in by the operator and kept in `sessionStorage`. On localhost the sign-in page offers to fill in the development key.
- **Single origin:** the API still sends no CORS headers. `/admin` and `/v1` are proxied by Vite in development (`OMNIGATE_API_URL`, default `http://127.0.0.1:5080`) and by nginx in Docker.
- **Examples:** `examples/python-openai-demo` (chat, SSE, cache, 429 failover) and `examples/dotnet-demo` (chat, SSE, cache), both with the official OpenAI SDK. The .NET one is part of the solution, so `dotnet build` covers it.
- **Containers:** multi-stage Alpine images that run as non-root. The one-shot service `migrate` (`OmniGate.Api.dll migrate`) updates the database before API and Worker start.
- **Secrets in Docker:** `OMNIGATE_ADMIN_KEY` and `OMNIGATE_MASTER_KEY`, see `.env.example`. The defaults equal `appsettings.Development.json`, so containers and `dotnet run` can share one database.
- 150 tests pass: 18 unit, the rest against real PostgreSQL, Redis and RabbitMQ. The dashboard has no automated tests; it was checked by hand in a browser against the full stack started from empty volumes, as were both examples.

## Phase 6 — Load Test, CI & README (done)
- **Load test** (`loadtests/failover.js`, about a minute): chat, repeated prompts, a burst against a rate limit, and a pool in which 3 of 4 keys answer 429. It creates its own model and keys and deletes them at the end; only its request logs remain.
- **Proof of failover:** a client cannot see one, so the script counts requests with more than one attempt in `/admin/logs`, and fails if there are none. With `Failover:MaxAttempts` set to 1 it fails, as it should.
- **Service `k6`** in `docker-compose.yml` has the profile `loadtest`, so `docker compose up` does not start it. Usage reporting to Grafana is switched off.
- **Results:** in the README. They are from a stack started from empty volumes, without other traffic. Medians vary by about 2 ms between runs.
- **CI** (`.github/workflows/ci.yml`): .NET build with warnings as errors and all tests; dashboard type check and build. Checked with actionlint, and its .NET steps in a Linux container, but it has not run on GitHub yet.
- **Screenshots:** the README shows `overview.png`, `keys-routing.png` and `request-logs.png` from `docs/images/`. They are still missing and appear as broken images until added.
- **Test fix:** `Broken_and_abandoned_responses_are_not_logged_as_success` failed on Linux, because its upstream's abort overtook the first chunk. The upstream now waits until the client has the start of the response.
- 150 tests pass, on Windows and on Linux.

## Commands
Whole stack, then http://127.0.0.1:5081:
```
docker compose up -d --build --wait
docker compose run --rm api seed
```
From source, with only the infrastructure in Docker:
```
docker compose up -d --wait postgres redis rabbitmq
dotnet ef database update -p src/OmniGate.Infrastructure -s src/OmniGate.Api
dotnet run --project src/OmniGate.Api -- seed
dotnet run --project src/OmniGate.Api
dotnet run --project src/OmniGate.Worker
npm run dev --prefix dashboard
```
Checks:
```
dotnet test > .tmp.log 2>&1
npm run build --prefix dashboard
docker compose run --rm k6
```

## Standing Notes
- `docker compose up` without service names also starts API, Worker and dashboard. The API container takes port 5080, so stop it before `dotnet run`.
- `seed` issues a key with 60 requests per minute. Create one with a higher limit through `POST /admin/keys/client`.
- `Encryption:MasterKey` is required at API startup. The key in `appsettings.Development.json` is for local use only; set `Encryption__MasterKey` elsewhere.
- Migrations are not applied at API startup. In Docker the `migrate` service does it; otherwise run the command above.
- The prompt cache is read before routing. After a rule is changed, disabled or deleted, cached answers for its model are still served until they expire (`PromptCache:Ttl`, 1 hour).
- If Redis is down, resting keys are shown as `Active`.
- The Worker has no HTTP endpoint, so its container has no health check.
- `/health` covers PostgreSQL, Redis and RabbitMQ. It is `Degraded` (still 200) without Redis or RabbitMQ, also for a moment after startup while RabbitMQ connects.
- `X-OmniGate-Mock-Fault` hits every mock key and therefore rests them all. To see a failover, name a key `x-429` or `x-500` next to a healthy one.
- StackExchange.Redis is still on 2.x. The reason was that 3.x pulls in Microsoft.Extensions 10 packages; EF Core 10 now does so too, so 3.x can be tried.
- MassTransit stays on 8.x (Apache 2.0): 9.x needs a commercial license. Its usage reporting to the vendor is switched off.
- `RequestLog` has no foreign keys on purpose, so async log writes survive key deletion. Nothing deletes old logs yet.
- Telemetry tests have their own containers (collection `telemetry`) because one of them stops RabbitMQ. `TelemetryPipeline` runs the API and Worker together on their own virtual host and database.
