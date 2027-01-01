import { Fragment, useCallback, useState } from 'react';
import { TrafficChart } from '../components/TrafficChart';
import { Card, Cell, ErrorNote, Field, Select, StatusBadge, Table } from '../components/ui';
import { formatMs, formatNumber, formatPercent, plural } from '../format';
import { useApi, usePolling } from '../hooks';

const PERIODS = [
  { hours: 1, label: 'Last hour' },
  { hours: 24, label: 'Last 24 hours' },
  { hours: 168, label: 'Last 7 days' },
  { hours: 720, label: 'Last 30 days' },
];

export function Overview() {
  const api = useApi();
  const [hours, setHours] = useState(24);
  const load = useCallback((signal: AbortSignal) => api.stats(hours, signal), [api, hours]);
  const { data: stats, error, isStale } = usePolling(load, 5000);

  return (
    <>
      <div className="flex items-end justify-between">
        <h1 className="text-lg font-semibold">Overview</h1>
        <Field label="Period">
          <Select value={hours} onChange={(event) => setHours(Number(event.target.value))}>
            {PERIODS.map((period) => (
              <option key={period.hours} value={period.hours}>
                {period.label}
              </option>
            ))}
          </Select>
        </Field>
      </div>
      <ErrorNote>{error}</ErrorNote>
      {stats && (
        <div className={`space-y-6 ${isStale ? 'opacity-60' : ''}`}>
          <dl className="grid grid-cols-2 gap-4 lg:grid-cols-4">
            <Tile label="Total requests" value={formatNumber(stats.totalRequests)} note="Everything clients sent" />
            <Tile label="Cache hit rate" value={formatPercent(stats.cacheHitRate)} note={plural(stats.cacheHits, 'hit')} />
            <Tile label="P95 latency" value={formatMs(stats.p95LatencyMs)} note="Cache hits included" />
            <Tile label="Error rate" value={formatPercent(stats.errorRate)} note={plural(stats.errors, 'error')} />
          </dl>

          <Card title="Requests by destination" hint="Who answered the clients' requests">
            <TrafficChart stats={stats} />
          </Card>

          <Card title="Providers" hint="Requests count for the last key tried. P95 covers provider calls only.">
            <Table
              columns={['Provider / key', 'Status', 'Requests', 'Errors', 'P95 latency', 'Prompt tokens', 'Completion tokens']}
              empty={stats.providers.length === 0 ? 'No provider keys yet. Add one under Keys & Routing.' : undefined}
            >
              {stats.providers.map((provider) => (
                <Fragment key={provider.provider}>
                  <tr className="bg-raised/40 font-medium">
                    <Cell>{provider.provider}</Cell>
                    <Cell />
                    <Cell>{formatNumber(provider.requests)}</Cell>
                    <Cell>{formatNumber(provider.errors)}</Cell>
                    <Cell />
                    <Cell>{formatNumber(provider.promptTokens)}</Cell>
                    <Cell>{formatNumber(provider.completionTokens)}</Cell>
                  </tr>
                  {provider.keys.map((key) => (
                    <tr key={key.id}>
                      <Cell className="pl-8!">{key.name ?? <span className="text-muted">{key.id.slice(0, 8)}</span>}</Cell>
                      <Cell>
                        <StatusBadge status={key.status} cooldownSeconds={key.cooldownSeconds} />
                      </Cell>
                      <Cell>{formatNumber(key.requests)}</Cell>
                      <Cell>{formatNumber(key.errors)}</Cell>
                      <Cell>{formatMs(key.p95LatencyMs)}</Cell>
                      <Cell>{formatNumber(key.promptTokens)}</Cell>
                      <Cell>{formatNumber(key.completionTokens)}</Cell>
                    </tr>
                  ))}
                </Fragment>
              ))}
            </Table>
          </Card>
        </div>
      )}
    </>
  );
}

const Tile = ({ label, value, note }: { label: string; value: string; note: string }) => (
  <div className="rounded-lg border border-line bg-surface px-4 py-3">
    <dt className="text-muted">{label}</dt>
    <dd className="mt-1 text-2xl font-semibold">{value}</dd>
    <dd className="text-xs text-muted">{note}</dd>
  </div>
);
