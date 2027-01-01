# OmniGate — Progress Log

## Current Status
- Next Phase: Phase 2
- Completed Phases: Phase 1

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

## Commands
```
docker compose up -d --wait
dotnet ef database update -p src/OmniGate.Infrastructure -s src/OmniGate.Api
dotnet run --project src/OmniGate.Api
dotnet test > .tmp.log 2>&1
```

## Handover Notes for Phase 2
- Auth: hash the bearer token with `IClientKeyService.Hash`, look it up by `ClientApiKey.KeyHash` (unique index), then check `IsUsableAt(now)`.
- Routing: `RoutingRule` rows for a model, ordered by `Priority` ascending, form the fallback chain. `UpstreamModel` null means pass the name through.
- Provider keys: decrypt `ProviderKey.EncryptedApiKey` with `ISecretProtector`. `BaseUrl` overrides the provider default.
- No seed data exists yet; the MockProvider needs a client key, a `Mock` provider key and a routing rule to be usable locally.
- `Encryption:MasterKey` is required at API startup. The key in `appsettings.Development.json` is for local use only; set `Encryption__MasterKey` elsewhere.
- Migrations are not applied at startup; run the command above.
- Tests: reuse `PostgresFixture` through `[Collection(PostgresCollection.Name)]`. The database is shared within the collection, so use unique data per test.
- `/health` covers PostgreSQL only. Add Redis and RabbitMQ checks when Phases 3 and 4 wire those clients.
- `RequestLog` has no foreign keys on purpose, so async log writes survive key deletion.
