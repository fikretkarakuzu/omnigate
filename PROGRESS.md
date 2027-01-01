# OmniGate — Progress Log

## Current Status
- Next Phase: Phase 4
- Completed Phases: Phase 1, Phase 2, Phase 3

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

## Commands
```
docker compose up -d --wait
dotnet ef database update -p src/OmniGate.Infrastructure -s src/OmniGate.Api
dotnet run --project src/OmniGate.Api -- seed
dotnet run --project src/OmniGate.Api
dotnet test > .tmp.log 2>&1
```

## Handover Notes for Phase 4
- `ChatCompletionResult` carries the response and cache status. `RequestLog` also needs the provider key id and attempt count, which only `ProviderRouter` knows; return them from there.
- Publish after the body has been relayed in `OpenAiEndpoints`. Requests rejected by `RateLimitMiddleware` never reach the endpoint, so they need their own publish if they should be logged.
- Cooldown statuses for `/admin/stats`: `IKeyPoolState.GetCooldownsAsync`.
- `/admin` is outside the `/v1` branch in `Program.cs`, so it gets neither client key auth, rate limiting nor OpenAI-format errors.
- Tests: `GatewayFixture` holds the containers, so add RabbitMQ there. `GatewayHost.StartAsync` gives each test its own database, empties Redis, and accepts configuration overrides.

## Standing Notes
- `Encryption:MasterKey` is required at API startup. The key in `appsettings.Development.json` is for local use only; set `Encryption__MasterKey` elsewhere.
- Migrations are not applied at startup; run the command above.
- `/health` covers PostgreSQL and Redis. Add a RabbitMQ check when Phase 4 wires that client.
- `X-OmniGate-Mock-Fault` hits every mock key and therefore rests them all. To see a failover, name a key `x-429` or `x-500` next to a healthy one.
- StackExchange.Redis stays on 2.x: 3.x pulls Microsoft.Extensions 10 packages into this net8.0 solution.
- `RequestLog` has no foreign keys on purpose, so async log writes survive key deletion. Nothing writes it until Phase 4.
