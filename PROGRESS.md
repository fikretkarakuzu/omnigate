# OmniGate — Progress Log

## Current Status
- Next Phase: Phase 3
- Completed Phases: Phase 1, Phase 2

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

## Commands
```
docker compose up -d --wait
dotnet ef database update -p src/OmniGate.Infrastructure -s src/OmniGate.Api
dotnet run --project src/OmniGate.Api -- seed
dotnet run --project src/OmniGate.Api
dotnet test > .tmp.log 2>&1
```

## Handover Notes for Phase 3
- `ChatCompletionService.SendAsync` uses only `routes[0]`. `FindRoutesAsync` already returns every candidate (rule priority, then key age), so rotation and failover belong in that method. Add `Weight` to `ProviderRoute`.
- Adapters never throw for upstream failures before the body; check `ProviderResponse.StatusCode` and dispose the response before retrying. A failure after the first byte cannot be retried.
- A bad provider credential arrives as 502, so a `5xx` cooldown rule covers it too.
- To test failover, use key names (`x-429` next to a healthy key); the fault header hits every mock key.
- Rate limiting: run it after `ClientApiKeyMiddleware`, which exposes the `ClientApiKey` (with `RequestsPerMinute`) via `HttpContext.Features`.
- Caching: `ProviderResponse.Body` is single-use and its chunks are reused buffers, so copy them when storing.
- Tests: `GatewayHost.StartAsync` gives each test its own database. It needs a Redis connection setting once Redis is wired.

## Standing Notes
- `Encryption:MasterKey` is required at API startup. The key in `appsettings.Development.json` is for local use only; set `Encryption__MasterKey` elsewhere.
- Migrations are not applied at startup; run the command above.
- `/health` covers PostgreSQL only. Add Redis and RabbitMQ checks when Phases 3 and 4 wire those clients.
- `RequestLog` has no foreign keys on purpose, so async log writes survive key deletion. Nothing writes it until Phase 4.
