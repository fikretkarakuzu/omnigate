# Operations

Settings, Admin API and runtime behavior. The reasons behind the behavior are in the README under
[Engineering Decisions & Trade-offs](../README.md#engineering-decisions--trade-offs).

## Settings

As environment variables, settings are written with a double underscore, for example `Admin__ApiKey`.

| Setting | Default | Notes |
|---|---|---|
| `ConnectionStrings:Postgres`, `:Redis`, `:RabbitMq` | | The Worker needs only PostgreSQL and RabbitMQ |
| `Admin:ApiKey` | | Required by the API, at least 32 characters |
| `Encryption:MasterKey` | | Required by the API, 256 bits as Base64. Provider keys stored under another master key become unreadable |
| `PromptCache:Ttl` | `01:00:00` | |
| `PromptCache:MaxResponseBytes` | 1 MiB | Larger responses are not cached |
| `Failover:MaxAttempts` | 5 | Provider keys tried per request, each at most once |
| `Failover:Cooldown` | `00:00:30` | Used when the provider sends no `Retry-After` |
| `Failover:MaxCooldown` | `00:10:00` | Caps the provider's `Retry-After` |
| `Telemetry:RetryLimit` | 8 | Worker: retries of a failed write |
| `Telemetry:MinRetryInterval`, `:MaxRetryInterval` | `00:00:01`, `00:01:00` | Worker: pauses between retries |

With Docker Compose, set the two secrets through `OMNIGATE_ADMIN_KEY` and `OMNIGATE_MASTER_KEY`, as described in
[`.env.example`](../.env.example).

## Admin API

Every path under `/admin` needs the header `X-Admin-Key` with the value of `Admin:ApiKey`. Errors are problem details
(`application/problem+json`).

| Endpoint | Notes |
|---|---|
| `GET /admin/keys` | `{clientKeys, providerKeys}`. Provider keys have a `status` (`Active`, `Cooldown`, `Disabled`) and `cooldownSeconds` |
| `POST /admin/keys/client` | `{name, requestsPerMinute?, expiresAt?}` returns `{key, clientKey}`. `key` is shown only here |
| `PATCH /admin/keys/client/{id}` | `{isActive}` |
| `DELETE /admin/keys/client/{id}` | Past logs are kept |
| `POST /admin/keys/provider` | `{name, provider, apiKey, baseUrl?, weight?}`. The secret is never returned |
| `PATCH /admin/keys/provider/{id}` | `{isEnabled}` |
| `DELETE /admin/keys/provider/{id}` | Past logs are kept |
| `GET /admin/routing-rules` | `{routingRules}`, by model and then priority |
| `POST /admin/routing-rules` | `{model, provider, upstreamModel?, priority?, isEnabled?}`. `409` if the model already has a rule with that priority |
| `PATCH /admin/routing-rules/{id}` | Any of the same fields. An empty `upstreamModel` removes the override |
| `DELETE /admin/routing-rules/{id}` | |
| `GET /admin/stats` | `hours` (default 24, at most 720). Totals, `cacheHitRate` and `errorRate` from 0 to 1, `p95LatencyMs`, and usage per provider key |
| `GET /admin/logs` | `page`, `pageSize` (default 50, at most 200). Newest first. Filters: `model`, `provider`, `providerKeyId`, `clientKeyId`, `statusCode`, `cacheHit`, `errorsOnly` |

`provider` is one of `OpenAI`, `Groq`, `Gemini` and `Mock`.

Rates and the overall P95 cover every logged request, including cache hits and rejections. The P95 per key covers
provider calls only.

## Health

`GET /health` checks PostgreSQL, Redis and RabbitMQ.

| State | Status | Meaning |
|---|---|---|
| `Healthy` | 200 | |
| `Degraded` | 200 | Redis or RabbitMQ is unreachable. Requests are still served. Also seen briefly after startup, while RabbitMQ connects |
| `Unhealthy` | 503 | PostgreSQL is unreachable, so no client can be authenticated |

While Redis is down, rate limits, prompt cache and cooldowns are off, and resting keys are shown as `Active`. The Worker
has no HTTP endpoint and therefore no health check.

## Routing and cache

- Rotation is a weighted round-robin among the keys of the rule with the best priority, followed by the fallback rules.
- If all attempts fail, the client gets the last failure. If every key is already resting, it gets a `503` with `Retry-After`, without a provider call.
- The prompt cache is read before routing. After a rule is changed, disabled or deleted, cached answers for its model are still served until they expire.
- The response header `X-OmniGate-Cache` is `HIT` or `MISS`, and absent if the request was not eligible. Only complete `200` JSON responses are stored, never streams or errors.

Redis keys: `omnigate:ratelimit:{clientKeyId}`, `omnigate:cache:{sha256}`, `omnigate:cooldown:{providerKeyId}` and
`omnigate:rotation:{provider}`.

## Request logs

- **Logged:** every authenticated `POST /v1/chat/completions`, including cache hits and rate-limited, failed or invalid requests. Requests without a valid client key and `GET /v1/models` are not logged.
- **Status 499:** the client disconnected before the response was complete. It does not count as an error.
- **Status 502 after a 200:** a provider that breaks off mid-stream is logged as `502`, although the client saw `200`.
- **Model** is empty if the request was rejected before its body was read, as with every rate-limited request.
- **Tokens** come from the provider's `usage`. Streams report it only if the client sends `stream_options.include_usage`. Cache hits have none.
- **Failover:** a log names the last key tried and the number of attempts.
- **Retention:** nothing deletes old logs yet.

## Dead letters

An event that the Worker cannot store after all retries, about four minutes, moves to the queue
`request-completed_error`. Its header `MT-Fault-Message` holds the cause. To replay events, move them back to
`request-completed`. The event id is the primary key of the log, so an event delivered twice is stored once.
