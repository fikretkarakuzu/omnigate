# OmniGate

[![CI](https://github.com/fikretkarakuzu/omnigate/actions/workflows/ci.yml/badge.svg)](https://github.com/fikretkarakuzu/omnigate/actions/workflows/ci.yml)

**A self-hosted, OpenAI-compatible LLM gateway.** Point any OpenAI SDK at it and get key failover, prompt caching,
rate limits and request logs without changing application code.

Built with C# / .NET 10, PostgreSQL, Redis, RabbitMQ and a small React dashboard.

## The problem

Applications that call LLM APIs directly run into the same four problems:

- **One provider key is a single point of failure.** When it hits its quota, users see `429` errors, even if another key still has room.
- **Identical prompts are paid for again and again.**
- **Provider keys spread** through every service that needs them, and are hard to rotate or revoke.
- **Nobody knows** who sent what, how long it took, or which key is failing.

OmniGate sits in between. Applications get their own revocable keys, and provider keys stay in one place.

## Features

- **Drop-in API:** `POST /v1/chat/completions` (JSON and SSE) and `GET /v1/models`. Unknown parameters are passed through, so new OpenAI options work without a gateway update.
- **Key pool with failover:** weighted round-robin over OpenAI, Groq, Gemini or any OpenAI-compatible endpoint. A key that answers `429` or `5xx` rests, and the same request moves on to the next key or to a fallback provider.
- **Prompt cache:** exact matches are answered from Redis. Used when `temperature` is `0`, or on request with `X-OmniGate-Cache: true`.
- **Rate limits:** a true sliding window per client key, atomic in Redis, with `Retry-After`.
- **Request logs:** every authenticated chat request is logged with latency, tokens, cache status and number of attempts, outside the request path.
- **Ops dashboard:** live metrics, key pool and routing rules, and a request log.
- **Built-in `MockProvider`:** deterministic answers, streaming and simulated failures. Every demo, test and benchmark here runs without a provider account.

## Architecture

```mermaid
flowchart LR
    client["Client app<br/>any OpenAI SDK"]
    dashboard["Ops dashboard<br/>React"]

    subgraph api["OmniGate.Api"]
        subgraph pipeline["Request pipeline"]
            guard["Client key auth<br/>and rate limit"] --> cache{"Prompt<br/>cache"}
            cache -- "MISS" --> router["Router and<br/>circuit breaker"]
        end
        buffer[["In-memory buffer<br/>10,000 events"]]
        admin["Admin API"]
    end

    keyA["Provider key A<br/>resting after a 429"]
    keyB["Provider key B<br/>healthy"]
    redis[("Redis<br/>limits, cache, cooldowns")]
    postgres[("PostgreSQL<br/>keys, rules, logs")]
    rabbit[["RabbitMQ"]]
    worker["OmniGate.Worker"]
    dlq[["Dead letter queue"]]

    client <-- "/v1<br/>JSON or SSE" --> guard
    router -- "1st try" --> keyA
    router <-- "failover" --> keyB
    pipeline <--> redis
    pipeline --> postgres

    guard -. "request finished" .-> buffer
    buffer -. "published in background" .-> rabbit
    rabbit -.-> worker
    worker -. "insert log" .-> postgres
    worker -. "retries exhausted" .-> dlq

    dashboard -- "/admin" --> admin
    admin --> postgres
```

Solid lines are the request path, dotted lines the asynchronous telemetry. Cache hits are answered without a provider and
logged like every other request.

| Path | Content |
|---|---|
| `src/OmniGate.Domain` | Entities and core interfaces |
| `src/OmniGate.Application` | Chat pipeline, routing and failover, cache key |
| `src/OmniGate.Infrastructure` | EF Core, Redis, RabbitMQ, encryption, provider adapters |
| `src/OmniGate.Api` | HTTP endpoints, middleware, Admin API |
| `src/OmniGate.Worker` | Writes request logs to PostgreSQL |
| `tests/OmniGate.Tests` | xUnit, against real PostgreSQL, Redis and RabbitMQ (Testcontainers) |
| `dashboard/` | Vite, React, TypeScript, Tailwind |
| `loadtests/`, `examples/` | k6 load test; Python and .NET demos with the official OpenAI SDKs |

## Quickstart

Needs Docker only. Start everything:

```
docker compose up -d --build --wait
```

Create the model `mock-gpt` and a client key, which is printed once:

```
docker compose run --rm api seed
```

Use it from any OpenAI SDK. Only `base_url` and `api_key` change:

```python
from openai import OpenAI
client = OpenAI(base_url="http://127.0.0.1:5080/v1", api_key="og-...")
print(client.chat.completions.create(model="mock-gpt", messages=[{"role": "user", "content": "Hello"}]))
```

The dashboard is at http://127.0.0.1:5081. Its sign-in page offers to fill in the development admin key. To use a real
provider, add its key and a routing rule under **Keys & Routing**; they apply to the next request.

> The default secrets are public development values, and all ports bind to `127.0.0.1`. Before you expose the stack, set
> your own as described in [`.env.example`](.env.example).

More complete clients, including streaming and a failover demo: [Python](examples/python-openai-demo),
[.NET](examples/dotnet-demo).

## Dashboard Screenshots

**Overview:** traffic, cache hit rate, P95 latency and errors

![Overview](docs/images/overview.png)

**Keys & Routing:** provider keys with live cooldowns, client keys and routing rules

![Keys and routing](docs/images/keys-routing.png)

**Request Logs:** every request with status, latency, provider key and attempts

![Request logs](docs/images/request-logs.png)

## Benchmark

[`loadtests/failover.js`](loadtests/failover.js) runs for about a minute and covers normal chat, repeated prompts, a
burst against a rate limit, and a key pool in which three of four keys start to fail. Against the running stack:

```
docker compose run --rm k6
```

Measured on a laptop (Intel Core i9-13900H, Windows 11, Docker Desktop) with load generator, gateway and all
infrastructure on the same machine:

| Latency | Requests | Median | P95 | P99 |
|---|---:|---:|---:|---:|
| Chat, not cacheable | 2,000 | 3.3 ms | 7.9 ms | 10.7 ms |
| Cache MISS (looks up, calls the provider, stores) | 1,000 | 3.8 ms | 9.7 ms | 13.5 ms |
| **Cache HIT** | 4,000 | **1.9 ms** | **4.8 ms** | **6.3 ms** |
| Chat while 3 of 4 provider keys answer `429` | 5,001 | 3.0 ms | 9.1 ms | 11.6 ms |

| Behavior | Result |
|---|---|
| Failover | **5,001 of 5,001 requests succeeded.** 15 upstream `429`s absorbed, 13 requests rescued by another key |
| Rate limit of 60 per minute, burst of 300 | Exactly 60 admitted, 240 rejected with `429` and `Retry-After` |
| Telemetry | 12,802 of 12,802 requests logged in PostgreSQL |

Medians vary by about 2 ms between runs on this machine. In every run, a HIT took about half as long as a MISS.

**How to read this**

- `MockProvider` answers instantly, so these are the gateway's own costs: authentication, rate limit, routing, Redis and PostgreSQL. With a real provider, a MISS additionally takes as long as the model does, while a HIT stays as fast as shown.
- The load was fixed at 350 requests per second for the first three rows and 200 for failover. It shows latency under steady load, not the maximum throughput.
- Few requests need a rescue because a failing key rests after its first `429`. All others never touch it.
- The client cannot see a failover, so the script counts them in the gateway's request logs. It fails if any request fails, if the limit is off by even one request, or if no failover took place.

## Engineering Decisions & Trade-offs

### Provider keys are encrypted, client keys are hashed

The gateway has to send provider keys upstream, so it must be able to read them: they are stored with AES-256-GCM, with a
random nonce per value and an authentication tag that exposes tampering. Client keys only ever need to be compared, so
only their SHA-256 hash is stored. A fast, unsalted hash would be wrong for passwords but is safe here, because the keys
are 256 random bits. It also allows a direct index lookup on every request.

*The price:* a lost client key cannot be shown again, only replaced. Whoever holds the master key can read all provider
keys. Rotating it is not automated yet; the stored format has a version byte to make that possible.

### Without Redis, the gateway keeps serving

Redis holds the limits, the cache and the cooldowns, none of which is needed to answer a request. If it fails, requests
pass through without them, and `/health` reports `Degraded` but still `200`, so load balancers keep the instance.

*The price:* during an outage, rate limits are not enforced. Failing closed would protect budgets better, but would turn
the loss of a cache into the loss of every application behind the gateway. PostgreSQL is the opposite case: without it no
client can be authenticated, so the gateway fails closed and `/health` returns `503`.

### Telemetry never blocks a request

Publishing to RabbitMQ can hang for as long as the broker is down. Requests therefore only write to a bounded in-memory
buffer of 10,000 events, and a background task publishes from there. The Worker retries failed writes for about four
minutes and then moves the event to a dead letter queue, from which it can be replayed. RabbitMQ may deliver an event
twice, so the event id is the primary key of the log and a repeat is ignored.

*The price:* logs are not an audit trail. Once the buffer is full, new events are dropped (and counted in a warning), and
a crash loses what is still in it. A normal shutdown drains it first.

### Streams are never buffered

Provider responses are read as soon as the headers arrive, and every chunk is flushed to the client at once. Memory use
does not grow with the length of an answer, and the first token is delayed only by the few milliseconds measured above.

*The price:* failover is only possible until the first byte is sent. A provider that breaks off mid-stream cannot be
hidden from the client; it is logged as `502`. Streams are not cached either.

### A rejected provider key becomes a 502, not a 401

If a provider answers `401` or `403`, the *gateway's* key is bad. Passing that on would send client developers looking
for a fault in their own key, and some providers repeat part of the rejected key in the message. Clients get a neutral
`502`, and the log names the key. Being a `5xx`, it also rests that key and triggers failover, so one revoked key goes
unnoticed by clients while others work.

### Request logs have no foreign keys

Logs arrive asynchronously, possibly after the key they refer to was deleted. A foreign key would reject exactly those
logs, or force a choice between deleting history and never deleting keys.

*The price:* the database does not guarantee that the ids in a log still exist. Logs of deleted keys show no name.

### The cache key covers every parameter

The cache key is a SHA-256 over the model, the messages and all other parameters. Hashing just the model and messages
would give more hits, but wrong ones: the same prompt with different `tools`, `response_format` or `max_tokens` needs a
different answer. The order of top-level parameters does not matter.

*The price:* any difference, even one that would not change the answer, is a MISS. Entries are shared between clients,
and after a routing change old answers remain until they expire (one hour by default).

## Development

Needs the .NET 10 SDK, Node 24 and Docker.

```
dotnet build
dotnet test
npm ci --prefix dashboard
npm run build --prefix dashboard
```

CI runs the same checks on every push and pull request to `main`. See [Development](docs/development.md) for running the
projects from source, and [Operations](docs/operations.md) for all settings, the Admin API reference and troubleshooting.
