// Load test for the four things OmniGate promises: proxying, prompt caching, strict rate limits, and key failover.
//
//   docker compose run --rm k6            (against the compose stack, which must be up)
//   k6 run loadtests/failover.js          (with a local k6)
//
// Everything runs on the built-in MockProvider, which answers instantly. The latencies are therefore the
// gateway's own overhead, without the time a real model needs.
//
// The test creates its own model, client keys and provider keys, and deletes them at the end. Only its request
// logs remain. Run it on a stack without other traffic: its failing keys join the shared pool of mock keys.

import http from 'k6/http';
import { check, sleep } from 'k6';
import { Counter, Trend } from 'k6/metrics';
import exec from 'k6/execution';

const BASE_URL = __ENV.OMNIGATE_BASE_URL || 'http://127.0.0.1:5080';
const ADMIN_KEY = __ENV.OMNIGATE_ADMIN_KEY || 'dev-admin-key-for-local-use-only-0000';

const RATE_LIMIT = 60; // requests per minute
const RATE_LIMIT_BURST = 300;
const FAILING_KEYS = 3; // next to one healthy key, and below Failover:MaxAttempts (5)
const REPEATS_PER_PROMPT = 4;

const chatLatency = new Trend('latency_chat', true);
const missLatency = new Trend('latency_cache_miss', true);
const hitLatency = new Trend('latency_cache_hit', true);
const failoverLatency = new Trend('latency_failover', true);
const sent = new Counter('requests_sent');
const logged = new Counter('requests_logged');
const admitted = new Counter('rate_limit_admitted');
const rejected = new Counter('rate_limit_rejected');
const rescued = new Counter('failover_rescued_requests');
const absorbed = new Counter('failover_absorbed_429s');

export const options = {
  summaryTrendStats: ['count', 'med', 'p(95)', 'p(99)', 'max'],
  scenarios: {
    // Lets the JIT and the connection pools settle. Not part of any latency figure.
    warmup: { executor: 'constant-arrival-rate', exec: 'warmup', rate: 100, duration: '5s', preAllocatedVUs: 20 },
    // Normal and cacheable traffic, side by side: 100 + 50 * (1 + 4) = 350 requests per second.
    chat: {
      executor: 'constant-arrival-rate', exec: 'chat', startTime: '6s',
      rate: 100, duration: '20s', preAllocatedVUs: 50,
    },
    cache: {
      executor: 'constant-arrival-rate', exec: 'cache', startTime: '6s',
      rate: 50, duration: '20s', preAllocatedVUs: 50,
    },
    // One client sends five times its limit, all at once.
    rate_limit: {
      executor: 'shared-iterations', exec: 'rateLimit', startTime: '27s',
      vus: 20, iterations: RATE_LIMIT_BURST, maxDuration: '10s',
    },
    // Three of four provider keys start answering 429.
    inject_faults: { executor: 'shared-iterations', exec: 'injectFaults', startTime: '30s', vus: 1, iterations: 1 },
    failover: {
      executor: 'constant-arrival-rate', exec: 'failover', startTime: '31s',
      rate: 200, duration: '25s', preAllocatedVUs: 50,
    },
  },
  thresholds: {
    checks: ['rate==1'],
    http_req_failed: ['rate==0'],
    'http_req_failed{scenario:failover}': ['rate==0'],
    rate_limit_admitted: [`count==${RATE_LIMIT}`],
    rate_limit_rejected: [`count==${RATE_LIMIT_BURST - RATE_LIMIT}`],
    // Without this, a run in which no request ever met a failing key would pass as well.
    failover_rescued_requests: ['count>0'],
  },
};

export function setup() {
  const model = `k6-${Date.now()}`;
  const createClient = (name, requestsPerMinute) => {
    const created = admin('POST', '/keys/client', { name: `${model}-${name}`, requestsPerMinute });
    return { id: created.clientKey.id, key: created.key };
  };
  const createProviderKey = (name) =>
    admin('POST', '/keys/provider', { name: `${model}-${name}`, provider: 'Mock', apiKey: 'unused' }).id;

  const healthyKey = createProviderKey('healthy');
  const failingKeys = [];
  for (let i = 1; i <= FAILING_KEYS; i++) {
    const id = createProviderKey(`${i}-429`); // the mock provider answers 429 to keys with this suffix
    admin('PATCH', `/keys/provider/${id}`, { isEnabled: false });
    failingKeys.push(id);
  }

  return {
    model,
    rule: admin('POST', '/routing-rules', { model, provider: 'Mock' }).id,
    healthyKey,
    failingKeys,
    clients: {
      regular: createClient('regular', 1000000),
      limited: createClient('limited', RATE_LIMIT),
      failover: createClient('failover', 1000000),
    },
  };
}

export function warmup(data) {
  send(data, data.clients.regular, `Warm up ${uniqueId()}`, { temperature: 0 });
}

export function chat(data) {
  const response = send(data, data.clients.regular, `Summarize ticket ${uniqueId()} in one sentence.`);
  chatLatency.add(response.timings.duration);
  check(response, { 'chat: answered': isCompletion });
}

export function cache(data) {
  const ask = () => send(data, data.clients.regular, question, { temperature: 0 });
  const question = `What is the refund policy for order ${uniqueId()}?`;

  const first = ask();
  missLatency.add(first.timings.duration);
  check(first, {
    'cache: answered': isCompletion,
    'cache: new prompt is a MISS': (r) => r.headers['X-Omnigate-Cache'] === 'MISS',
  });

  for (let i = 0; i < REPEATS_PER_PROMPT; i++) {
    const repeated = ask();
    hitLatency.add(repeated.timings.duration);
    check(repeated, {
      'cache: repeated prompt is a HIT': (r) => r.headers['X-Omnigate-Cache'] === 'HIT',
      'cache: HIT equals the original answer': (r) => r.body === first.body,
    });
  }
}

export function rateLimit(data) {
  const response = send(data, data.clients.limited, `Burst ${uniqueId()}`, {}, http.expectedStatuses(200, 429));
  if (response.status === 200) {
    admitted.add(1);
    return;
  }

  rejected.add(1);
  check(response, {
    'rate limit: rejected with 429': (r) => r.status === 429,
    'rate limit: has an OpenAI error code': (r) => r.json('error.code') === 'rate_limit_exceeded',
    'rate limit: Retry-After is within the window': (r) => {
      const seconds = Number(r.headers['Retry-After']);
      return seconds >= 1 && seconds <= 60;
    },
  });
}

export function injectFaults(data) {
  data.failingKeys.forEach((id) => admin('PATCH', `/keys/provider/${id}`, { isEnabled: true }));
}

export function failover(data) {
  const response = send(data, data.clients.failover, `Translate message ${uniqueId()} to French.`);
  failoverLatency.add(response.timings.duration);
  check(response, { 'failover: client sees a normal answer': isCompletion });
}

export function teardown(data) {
  const clients = Object.values(data.clients);
  logged.add(waitForLogs(clients));

  // The client cannot see a failover, so the proof comes from the gateway's own logs.
  for (let page = 1; ; page++) {
    const logs = admin('GET', `/logs?clientKeyId=${data.clients.failover.id}&pageSize=200&page=${page}`);
    for (const log of logs.items.filter((l) => l.upstreamAttempts > 1)) {
      absorbed.add(log.upstreamAttempts - 1);
      if (log.statusCode === 200) {
        rescued.add(1);
      }
    }
    if (page * logs.pageSize >= logs.total) {
      break;
    }
  }

  admin('DELETE', `/routing-rules/${data.rule}`);
  [data.healthyKey, ...data.failingKeys].forEach((id) => admin('DELETE', `/keys/provider/${id}`));
  clients.forEach((client) => admin('DELETE', `/keys/client/${client.id}`));
}

/** Logs arrive through RabbitMQ and the worker, so wait until their number stops growing. */
function waitForLogs(clients) {
  const count = () =>
    clients.reduce((sum, client) => sum + admin('GET', `/logs?clientKeyId=${client.id}&pageSize=1`).total, 0);
  let total = count();
  for (let unchanged = 0; unchanged < 4; ) {
    sleep(0.5);
    const now = count();
    unchanged = now === total ? unchanged + 1 : 0;
    total = now;
  }
  return total;
}

function send(data, client, text, parameters = {}, expected = http.expectedStatuses(200)) {
  sent.add(1);
  const body = {
    model: data.model,
    messages: [
      { role: 'system', content: 'You are a concise support assistant.' },
      { role: 'user', content: text },
    ],
    ...parameters,
  };
  return http.post(`${BASE_URL}/v1/chat/completions`, JSON.stringify(body), {
    headers: { Authorization: `Bearer ${client.key}`, 'Content-Type': 'application/json' },
    responseCallback: expected,
    tags: { name: 'chat/completions' },
  });
}

function admin(method, path, body) {
  const response = http.request(method, `${BASE_URL}/admin${path}`, body ? JSON.stringify(body) : null, {
    headers: { 'X-Admin-Key': ADMIN_KEY, 'Content-Type': 'application/json' },
    tags: { name: 'admin' },
  });
  if (response.status < 200 || response.status > 299) {
    exec.test.abort(`${method} /admin${path} answered ${response.status}: ${response.body}`);
  }
  return response.body ? response.json() : null;
}

function isCompletion(response) {
  return response.status === 200 && response.json('choices.0.message.content').startsWith('Mock response to:');
}

function uniqueId() {
  return `${exec.scenario.name}-${exec.scenario.iterationInTest}`;
}

export function handleSummary(data) {
  const values = (name) => (data.metrics[name] ? data.metrics[name].values : {});
  const count = (name) => values(name).count || 0;
  const ms = (value) => (value === undefined ? '-' : value.toFixed(2)).padStart(9);
  const latency = (label, name) => {
    const v = values(name);
    return `  ${label.padEnd(22)}${String(v.count || 0).padStart(9)}${ms(v.med)}${ms(v['p(95)'])}${ms(v['p(99)'])}${ms(v.max)}`;
  };
  const failures = Object.entries(data.metrics).flatMap(([name, metric]) =>
    Object.entries(metric.thresholds || {}).filter(([, t]) => !t.ok).map(([rule]) => `  FAILED ${name}: ${rule}`));
  const failoverRequests = count('latency_failover');
  const failoverErrors = values('http_req_failed{scenario:failover}').passes || 0; // "passes" counts failed requests

  return {
    stdout: [
      '',
      'Latency in ms             requests   median      p95      p99      max',
      latency('Chat, not cacheable', 'latency_chat'),
      latency('Cache MISS', 'latency_cache_miss'),
      latency('Cache HIT', 'latency_cache_hit'),
      latency('Chat during failover', 'latency_failover'),
      '',
      `Failover    ${FAILING_KEYS} of ${FAILING_KEYS + 1} keys answer 429: ${failoverRequests - failoverErrors} of ${failoverRequests} requests succeeded`,
      `            ${count('failover_absorbed_429s')} upstream 429s absorbed, ${count('failover_rescued_requests')} requests rescued by another key`,
      `Rate limit  ${RATE_LIMIT}/min, burst of ${RATE_LIMIT_BURST}: ${count('rate_limit_admitted')} admitted, ${count('rate_limit_rejected')} rejected with 429`,
      `Telemetry   ${count('requests_logged')} of ${count('requests_sent')} requests logged in PostgreSQL`,
      `Load        ${count('dropped_iterations')} iterations dropped by k6`,
      '',
      failures.length === 0 ? 'All thresholds passed.' : `Thresholds:\n${failures.join('\n')}`,
      '',
    ].join('\n'),
  };
}
