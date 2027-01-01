import { useState } from 'react';
import type { Stats } from '../api';
import { formatNumber, formatPercent, plural } from '../format';

interface Row {
  label: string;
  requests: number;
  errors: number;
}

/** Every logged request appears in exactly one row, so the rows add up to the total. */
function toRows(stats: Stats): Row[] {
  const rows: Row[] = stats.providers.map(({ provider, requests, errors }) => ({ label: provider, requests, errors }));
  const routed = rows.reduce((sum, row) => sum + row.requests, 0);
  const failed = rows.reduce((sum, row) => sum + row.errors, 0);
  // The totals are queried a moment before the providers, so under load the difference can be off by a few.
  const unrouted = Math.max(0, stats.totalRequests - stats.cacheHits - routed);
  return [
    { label: 'Cache', requests: stats.cacheHits, errors: 0 },
    ...rows,
    { label: 'No provider', requests: unrouted, errors: Math.min(unrouted, Math.max(0, stats.errors - failed)) },
  ];
}

export function TrafficChart({ stats }: { stats: Stats }) {
  const [active, setActive] = useState<string>();
  const rows = toRows(stats);
  const max = Math.max(1, ...rows.map((row) => row.requests));

  return (
    <figure className="px-4 pb-4">
      <ul className="grid gap-1">
        {rows.map((row) => {
          const succeeded = row.requests - row.errors;
          const width = (part: number) => `${(part / max) * 100}%`;
          return (
            <li
              key={row.label}
              tabIndex={0}
              aria-label={`${row.label}: ${plural(row.requests, 'request')}, ${plural(row.errors, 'error')}`}
              onPointerEnter={() => setActive(row.label)}
              onPointerLeave={() => setActive(undefined)}
              onFocus={() => setActive(row.label)}
              onBlur={() => setActive(undefined)}
              className="relative grid grid-cols-[6.5rem_1fr] items-center gap-3 rounded-md py-1.5 hover:bg-raised/60"
            >
              <span className="text-right text-muted">{row.label}</span>
              {/* The right margin leaves room for the value beside the longest bar. */}
              <span className="mr-16 flex h-4 items-center gap-0.5 border-l border-edge">
                {succeeded > 0 && (
                  <span
                    className={`h-full min-w-0.5 bg-accent ${row.errors > 0 ? '' : 'rounded-r'}`}
                    style={{ width: width(succeeded) }}
                  />
                )}
                {row.errors > 0 && (
                  <span className="h-full min-w-0.5 rounded-r bg-critical" style={{ width: width(row.errors) }} />
                )}
                <span className="pl-1.5 tabular-nums">{formatNumber(row.requests)}</span>
              </span>
              {active === row.label && (
                <span
                  role="tooltip"
                  className="pointer-events-none absolute top-full left-30 z-10 rounded-md border border-edge bg-raised px-3 py-2 text-xs whitespace-nowrap shadow-lg"
                >
                  <TooltipLine color="bg-accent" value={formatNumber(succeeded)} label="without error" />
                  <TooltipLine
                    color="bg-critical"
                    value={formatNumber(row.errors)}
                    label={`errors (${formatPercent(row.requests && row.errors / row.requests)})`}
                  />
                </span>
              )}
            </li>
          );
        })}
      </ul>
      <figcaption className="mt-3 flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted">
        <span className="flex items-center gap-1.5">
          <span aria-hidden className="size-2.5 rounded-xs bg-accent" /> Without error
        </span>
        <span className="flex items-center gap-1.5">
          <span aria-hidden className="size-2.5 rounded-xs bg-critical" /> Errors
        </span>
        <span>"No provider": rate-limited, invalid or not routable, so no provider was called.</span>
      </figcaption>
    </figure>
  );
}

const TooltipLine = ({ color, value, label }: { color: string; value: string; label: string }) => (
  <span className="flex items-center gap-2">
    <span aria-hidden className={`h-0.5 w-3 ${color}`} />
    <strong className="tabular-nums">{value}</strong>
    <span className="text-muted">{label}</span>
  </span>
);
