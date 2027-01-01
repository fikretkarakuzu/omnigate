# OmniGate — Progress Log

## Current Status
- Next Phase: Phase 5
- Completed Phases: Phase 1, Phase 2, Phase 3, Phase 4

## Environment
- .NET SDK 10.0.203. No .NET 9 runtime is installed, so all projects target `net8.0` (set in `Directory.Build.props`, warnings are errors).
- EF Core 8.0.34, Npgsql provider 8.0.11, `dotnet-ef` 8.0.28 (prints a harmless "older than runtime" notice).

| Service | Host port | Override variable | Dev credentials |
|---|---|---|---|
| API | 5080 | `ASPNETCORE_URLS` | |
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
| `GET /admin/stats?hours=24` | totals, `cacheHitRate`, `errorRate` (0 to 1), `p95LatencyMs`, and `providers[].keys[]`; up to 720 hours |
| `GET /admin/logs?page=1&pageSize=50` | `{page, pageSize, total, items}`, newest first; filters `model`, `provider`, `providerKeyId`, `clientKeyId`, `statusCode`, `cacheHit`, `errorsOnly` |

- Errors are all statuses from 400 except 499. Rates and the overall P95 cover every logged request, including cache hits and rejections; the P95 per key covers provider calls only.
- 130 tests pass: 18 unit, the rest against real PostgreSQL, Redis and RabbitMQ. Also checked by hand with the real API and Worker on the compose stack: a request shows up in `/admin/logs` after about 20 ms.

## Commands
```
docker compose up -d --wait
dotnet ef database update -p src/OmniGate.Infrastructure -s src/OmniGate.Api
dotnet run --project src/OmniGate.Api -- seed
dotnet run --project src/OmniGate.Api
dotnet run --project src/OmniGate.Worker
dotnet test > .tmp.log 2>&1
```

## Handover Notes for Phase 5
- The API sends no CORS headers. Serve the dashboard from the same origin: a Vite proxy for `/admin` to `http://127.0.0.1:5080` in development, a reverse proxy in Docker.
- Let the operator enter the admin key in the dashboard. Built into the bundle, it would be public.
- There is no endpoint for routing rules. A new provider key only serves models that have a rule for its provider, and `seed` only creates `mock-gpt` → Mock.
- To show a `Cooldown` badge, add a Mock key whose name ends in `-429` (5 s) or `-500` (30 s) next to `mock-primary` and send a few requests.
- If Redis is down, resting keys are shown as `Active`.
- In Docker, both API and Worker need `ConnectionStrings__Postgres` and `ConnectionStrings__RabbitMq`; the API also needs `ConnectionStrings__Redis`, `Encryption__MasterKey` and `Admin__ApiKey`. Something has to apply the migrations first.
- The Worker has no HTTP endpoint, so its container cannot use `/health`.

## Standing Notes
- `Encryption:MasterKey` is required at API startup. The key in `appsettings.Development.json` is for local use only; set `Encryption__MasterKey` elsewhere.
- Migrations are not applied at startup; run the command above.
- `/health` covers PostgreSQL, Redis and RabbitMQ. It is `Degraded` (still 200) without Redis or RabbitMQ, also for a moment after startup while RabbitMQ connects.
- `X-OmniGate-Mock-Fault` hits every mock key and therefore rests them all. To see a failover, name a key `x-429` or `x-500` next to a healthy one.
- StackExchange.Redis stays on 2.x: 3.x pulls Microsoft.Extensions 10 packages into this net8.0 solution.
- MassTransit stays on 8.x (Apache 2.0): 9.x needs a commercial license. Its usage reporting to the vendor is switched off.
- `RequestLog` has no foreign keys on purpose, so async log writes survive key deletion. Nothing deletes old logs yet.
- Telemetry tests have their own containers (collection `telemetry`) because one of them stops RabbitMQ. `TelemetryPipeline` runs the API and Worker together on their own virtual host and database.
