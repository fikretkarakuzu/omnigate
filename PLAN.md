# OmniGate — Execution Plan

## Phase 1: Solution Skeleton, Docker Infra & Data Model
- Create `.gitignore` (include `.claude/settings.local.json`, `run-phases.ps1`, `.tmp.log`), solution, and all C# projects.
- Add `docker-compose.yml` (PostgreSQL 16, Redis 7, RabbitMQ 3 with healthchecks).
- Implement Domain entities (`ClientApiKey`, `ProviderKey`, `RoutingRule`, `RequestLog`), EF Core `OmniGateDbContext`, initial migration, AES-GCM encryption service, SHA-256 key hashing, and `/health` endpoint.
- **Done Criteria:** `docker compose up -d` healthy, `dotnet build` succeeds with zero errors, EF migration applies cleanly.

## Phase 2: OpenAI-Compatible Proxy, MockProvider & SSE Streaming
- Implement `POST /v1/chat/completions` and `GET /v1/models` with Client API Key auth middleware.
- Build `ILlmProviderAdapter` with OpenAI-compatible HTTP adapter (works for OpenAI/Groq/Gemini OpenAI endpoint) AND built-in `MockProvider` (supports normal JSON, SSE chunk streaming, configurable `429`/`500` fault injection by key header/name).
- Stream SSE responses directly without buffering full payload in memory.
- **Done Criteria:** Unit tests pass for auth, non-streaming, and SSE streaming via `MockProvider`.

## Phase 3: Redis Cache, Sliding Window Rate Limiter & Circuit Breaker
- Implement Redis Sliding Window rate limiter (RPM per client key) returning `429 Too Many Requests` + `Retry-After`.
- Implement Redis exact prompt cache (SHA-256 of model + messages) when `temperature == 0` or `X-OmniGate-Cache: true`; return `X-OmniGate-Cache: HIT/MISS` header.
- Implement Redis-backed weighted/round-robin provider key rotation with Circuit Breaker: on `429`/`5xx`, put failing key into Redis cooldown TTL and seamlessly retry next healthy key or fallback provider.
- **Done Criteria:** xUnit + Testcontainers (Redis) integration tests prove cache hit, rate-limit `429`, and seamless failover on simulated `429`.

## Phase 4: RabbitMQ Async Telemetry, Worker & Admin API
- Configure MassTransit + RabbitMQ to publish `RequestCompletedEvent` non-blockingly after proxy responses.
- Implement `OmniGate.Worker` consumer writing `RequestLog` records to PostgreSQL with exponential retry and Dead Letter Queue (DLQ).
- Add `/admin/keys`, `/admin/stats` (cache hit rate, P95 latency, error count, key cooldown statuses), and `/admin/logs` endpoints protected by an Admin API key.
- **Done Criteria:** End-to-end Testcontainers (Postgres + Redis + RabbitMQ) tests confirm proxy latency stays decoupled and logs persist in PostgreSQL.

## Phase 5: Thin Ops Dashboard & Drop-in Examples
- Build `dashboard/` (Vite + React + TypeScript + Tailwind) with 3 clean views: Overview Metrics, Provider Key Pool (`Active`/`Cooldown` badges + add/toggle key form), and Recent Request Logs.
- Add `examples/python-openai-demo/` and `examples/dotnet-demo/` showing one-line `base_url` integration against `MockProvider`.
- Add `Dockerfile` for Api, Worker, and Dashboard and wire them cleanly in `docker-compose.yml`.
- **Done Criteria:** `npm run build` succeeds, dashboard renders live API data, example demos run cleanly.

## Phase 6: k6 Load Test, GitHub Actions CI & Portfolio README
- Add `loadtests/failover.js` (k6 script exercising cache hits, rate limits, and `429` key failover).
- Add `.github/workflows/ci.yml` running `dotnet build`, `dotnet test`, and dashboard `npm run build`.
- Write a crisp English `README.md` with problem statement, Mermaid architecture diagram, one-command quickstart, integration snippet, and an "Engineering Trade-offs" section.
- **Done Criteria:** Full `dotnet test` and `npm run build` green, clean git history, and `ALL_DONE` written to `PROGRESS.md`.