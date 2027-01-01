import { useCallback, useState } from 'react';
import { PROVIDERS, type RequestLog } from '../api';
import { Badge, Button, Card, Cell, ErrorNote, Field, Select, Table } from '../components/ui';
import { formatLogTime, formatMs, formatNumber } from '../format';
import { useApi, usePolling } from '../hooks';

const PAGE_SIZE = 25;
const STATUS_CODES = [200, 400, 404, 429, 499, 500, 502, 503, 504];
const NO_FILTERS = { status: '', cacheHit: '', provider: '' };

export function Logs() {
  const api = useApi();
  const [filters, setFilters] = useState(NO_FILTERS);
  const [page, setPage] = useState(1);

  const load = useCallback(
    (signal: AbortSignal) => {
      const query = new URLSearchParams({ page: String(page), pageSize: String(PAGE_SIZE) });
      if (filters.status === 'errors') {
        query.set('errorsOnly', 'true');
      } else if (filters.status) {
        query.set('statusCode', filters.status);
      }
      if (filters.cacheHit) {
        query.set('cacheHit', filters.cacheHit);
      }
      if (filters.provider) {
        query.set('provider', filters.provider);
      }
      return api.logs(query, signal);
    },
    [api, filters, page],
  );
  // Only the first page is live: on later ones, new requests would push rows away while they are being read.
  const { data, error, isStale } = usePolling(load, page === 1 ? 4000 : null);

  const setFilter = (change: Partial<typeof filters>) => {
    setFilters({ ...filters, ...change });
    setPage(1);
  };
  const lastPage = data ? Math.max(1, Math.ceil(data.total / PAGE_SIZE)) : 1;
  const isFiltered = Object.values(filters).some(Boolean);

  return (
    <>
      <h1 className="text-lg font-semibold">Request Logs</h1>
      <div className="flex flex-wrap items-end gap-3">
        <Field label="Status">
          <Select value={filters.status} onChange={(event) => setFilter({ status: event.target.value })}>
            <option value="">All</option>
            <option value="errors">Errors only</option>
            {STATUS_CODES.map((code) => (
              <option key={code}>{code}</option>
            ))}
          </Select>
        </Field>
        <Field label="Cache">
          <Select value={filters.cacheHit} onChange={(event) => setFilter({ cacheHit: event.target.value })}>
            <option value="">All</option>
            <option value="true">Hit</option>
            <option value="false">No hit</option>
          </Select>
        </Field>
        <Field label="Provider">
          <Select value={filters.provider} onChange={(event) => setFilter({ provider: event.target.value })}>
            <option value="">All</option>
            {PROVIDERS.map((provider) => (
              <option key={provider}>{provider}</option>
            ))}
          </Select>
        </Field>
        {isFiltered && <Button onClick={() => setFilter(NO_FILTERS)}>Clear filters</Button>}
      </div>
      <ErrorNote>{error}</ErrorNote>
      {data && (
        <div className={isStale ? 'opacity-60' : undefined}>
          <Card
            title="Requests"
            hint={page === 1 ? 'Newest first, updated live' : 'Newest first. Live updates are paused on older pages.'}
            actions={
              <div className="flex items-center gap-3 text-muted">
                <span className="tabular-nums">
                  {data.items.length === 0
                    ? '0'
                    : `${formatNumber((data.page - 1) * PAGE_SIZE + 1)}–${formatNumber((data.page - 1) * PAGE_SIZE + data.items.length)}`}{' '}
                  of {formatNumber(data.total)}
                </span>
                <Button disabled={page === 1} onClick={() => setPage(page - 1)}>
                  Newer
                </Button>
                <Button disabled={page >= lastPage} onClick={() => setPage(page + 1)}>
                  Older
                </Button>
              </div>
            }
          >
            <Table
              columns={['Time', 'Status', 'Model', 'Client', 'Provider / key', 'Cache', 'Attempts', 'Latency', 'Tokens in + out', 'Error']}
              empty={
                data.items.length > 0 ? undefined
                : isFiltered ? 'No request matches these filters.'
                : 'No requests yet.'
              }
            >
              {data.items.map((log) => (
                <LogRow key={log.id} log={log} />
              ))}
            </Table>
          </Card>
        </div>
      )}
    </>
  );
}

function LogRow({ log }: { log: RequestLog }) {
  return (
    <tr>
      <Cell className="text-muted">{formatLogTime(log.createdAt)}</Cell>
      <Cell>
        <Badge tone={toneOf(log.statusCode)}>{log.statusCode}</Badge>
      </Cell>
      <Cell>
        {log.model ?? '–'}
        {log.isStreaming && <span className="ml-2 text-xs text-muted">stream</span>}
      </Cell>
      <Cell>{log.clientKeyName ?? <span className="text-muted">{log.clientApiKeyId.slice(0, 8)}</span>}</Cell>
      <Cell>
        {log.provider ?? '–'}
        {log.provider && (
          <span className="ml-2 text-xs text-muted">{log.providerKeyName ?? log.providerKeyId?.slice(0, 8)}</span>
        )}
      </Cell>
      <Cell>{log.isCacheHit ? <Badge tone="good">HIT</Badge> : '–'}</Cell>
      <Cell>{log.upstreamAttempts > 1 ? <Badge tone="warning">{log.upstreamAttempts} (failover)</Badge> : log.upstreamAttempts}</Cell>
      <Cell>{formatMs(log.latencyMs)}</Cell>
      <Cell>{log.promptTokens === null ? '–' : `${log.promptTokens} + ${log.completionTokens ?? 0}`}</Cell>
      <Cell className="min-w-48 text-muted whitespace-normal!">{log.errorMessage}</Cell>
    </tr>
  );
}

function toneOf(statusCode: number) {
  if (statusCode < 400) {
    return 'good';
  }
  // 499: the client hung up, which is not a failure of the gateway.
  return statusCode === 499 ? 'neutral' : statusCode < 500 ? 'warning' : 'critical';
}
