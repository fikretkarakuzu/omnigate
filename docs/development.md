# Development

Needs the .NET 10 SDK, Node 24 and Docker. To only run OmniGate, the [Quickstart](../README.md#quickstart) needs Docker
alone.

## Run from source

Start the infrastructure, create the database tables, and create the model `mock-gpt` with a client key:

```
docker compose up -d --wait postgres redis rabbitmq
dotnet run --project src/OmniGate.Api -- migrate
dotnet run --project src/OmniGate.Api -- seed
```

Then run each of these in its own terminal:

```
dotnet run --project src/OmniGate.Api
dotnet run --project src/OmniGate.Worker
npm ci --prefix dashboard
npm run dev --prefix dashboard
```

- `docker compose up` without service names also starts the API in a container, which takes port 5080. Stop it before running the API from source.
- The API does not apply migrations at startup. Run `migrate` again after pulling a new one. In Docker, the `migrate` service does this.
- Each `seed` run prints a new client key, limited to 60 requests per minute. Create keys with other limits in the dashboard or through the [Admin API](operations.md#admin-api).

## Ports and development credentials

All ports bind to `127.0.0.1`. The credentials are public development values.

| Service | Port | Override in Docker | Credentials |
|---|---|---|---|
| Dashboard | 5081 in Docker, 5173 with `npm run dev` | `OMNIGATE_DASHBOARD_PORT` | admin key from `appsettings.Development.json` |
| API | 5080 | `OMNIGATE_API_PORT` | client key from `seed` |
| PostgreSQL 16 | 5433 | `OMNIGATE_POSTGRES_PORT` | `omnigate` / `omnigate_dev`, database `omnigate` |
| Redis 7 | 6379 | `OMNIGATE_REDIS_PORT` | none |
| RabbitMQ 3 | 5672, management UI 15672 | `OMNIGATE_RABBITMQ_PORT`, `OMNIGATE_RABBITMQ_UI_PORT` | `omnigate` / `omnigate_dev` |

Connect to `127.0.0.1` rather than `localhost`. On Windows, the refused IPv6 attempt otherwise delays every new
connection.

The API sends no CORS headers, so the browser must see a single origin. Vite proxies `/admin` and `/v1` in development,
nginx does so in Docker. To point the Vite proxy at another API, set `OMNIGATE_API_URL`.

## Checks

```
dotnet test
npm run build --prefix dashboard
docker compose run --rm k6
```

- The integration tests start their own PostgreSQL, Redis and RabbitMQ with Testcontainers, so Docker must be running. They do not use the compose stack.
- The telemetry tests have separate containers, because one of them stops RabbitMQ.
- The dashboard has a type check and a build, but no automated tests.
- The [load test](../loadtests/failover.js) creates its own model and keys and deletes them afterwards. Its request logs remain.

## Simulating provider failures

`MockProvider` fails on request, in one of two ways:

| Trigger | Effect |
|---|---|
| Provider key whose name ends in `-429` or `-500` | Only this key fails. Put it next to a healthy key to see a failover |
| Request header `X-OmniGate-Mock-Fault: 429` or `500` | Every mock key fails, so all of them are rested |

## Dependencies

MassTransit stays on 8.x, which is licensed under Apache 2.0. Version 9 needs a commercial license.
