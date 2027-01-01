# OmniGate — Engineering Rules & Context

## Mission
OpenAI-compatible, drop-in LLM API Gateway & Smart Key Router built with C#/.NET, PostgreSQL, Redis, RabbitMQ, and a thin React Ops Dashboard.

## Tech Stack & Architecture
- **Backend:** C# .NET (detect installed SDK via `dotnet --version`; target `net9.0` if available, else `net8.0`).
- **Solution Layout:**
  - `src/OmniGate.Domain` (entities, enums, domain interfaces)
  - `src/OmniGate.Application` (routing, caching, rate-limiting, DTOs, services)
  - `src/OmniGate.Infrastructure` (EF Core/PostgreSQL, StackExchange.Redis, MassTransit/RabbitMQ, AES-GCM crypto, LLM provider adapters)
  - `src/OmniGate.Api` (Minimal API / Controllers, auth & rate-limit middleware, SSE streaming, admin endpoints)
  - `src/OmniGate.Worker` (MassTransit consumers persisting telemetry logs to PostgreSQL with retry + DLQ)
  - `tests/OmniGate.Tests` (xUnit + Testcontainers for real Postgres, Redis, RabbitMQ)
  - `dashboard/` (Vite + React + TypeScript + Tailwind — thin Ops UI, max 3 views)
  - `examples/` (drop-in Python `openai` SDK and C# client demos)
- **Local Infra:** `docker-compose.yml` running PostgreSQL 16, Redis 7, and RabbitMQ 3 (with management UI).

## Non-Negotiable Rules
1. **Security:** Encrypt provider API keys at rest with AES-GCM. Store client API keys as SHA-256 hashes only (never plaintext).
2. **Built-in MockProvider:** Always support a deterministic `MockProvider` able to simulate normal responses, SSE streaming, HTTP `429`, and `500` failures so every demo and test runs with zero external API spend.
3. **Context Hygiene:** Redirect verbose build/test logs to `.tmp.log` and inspect only the last 30 lines (e.g., `dotnet test > .tmp.log 2>&1` then read tail). Delete `.tmp.log` before committing.
4. **No Fake Tests:** Integration tests must validate real Redis/Postgres/RabbitMQ behavior via Testcontainers.
5. **Phase Discipline:** Implement ONLY one unchecked phase per session from `PLAN.md`. After build + tests pass, update `PROGRESS.md` and create a clean conventional git commit. Never force-push.