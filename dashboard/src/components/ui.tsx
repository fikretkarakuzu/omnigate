import { useEffect, useState, type ComponentProps, type ReactNode } from 'react';
import type { KeyStatus } from '../api';

const join = (...classes: (string | undefined)[]) => classes.filter(Boolean).join(' ');

const BUTTON_STYLES = {
  primary: 'border-transparent bg-accent-strong text-white hover:bg-accent-strong/85',
  plain: 'border-line bg-surface text-ink hover:bg-raised',
  danger: 'border-transparent bg-critical text-white hover:bg-critical/85',
};

export function Button({
  variant = 'plain',
  className,
  ...props
}: ComponentProps<'button'> & { variant?: keyof typeof BUTTON_STYLES }) {
  return (
    <button
      type="button"
      className={join(
        'rounded-md border px-3 py-1.5 font-medium whitespace-nowrap disabled:opacity-50',
        BUTTON_STYLES[variant],
        className,
      )}
      {...props}
    />
  );
}

/** Asks once more before it acts. */
export function DeleteButton({ label, disabled, onConfirm }: { label: string; disabled: boolean; onConfirm: () => void }) {
  const [armed, setArmed] = useState(false);

  useEffect(() => {
    if (armed) {
      const timer = window.setTimeout(() => setArmed(false), 4000);
      return () => window.clearTimeout(timer);
    }
  }, [armed]);

  return (
    <Button
      variant={armed ? 'danger' : 'plain'}
      disabled={disabled}
      aria-label={armed ? `Confirm: delete ${label}` : `Delete ${label}`}
      onBlur={() => setArmed(false)}
      onClick={() => {
        if (armed) {
          onConfirm();
        }
        setArmed(!armed);
      }}
    >
      {armed ? 'Confirm' : 'Delete'}
    </Button>
  );
}

export function Toggle({
  label,
  checked,
  disabled,
  onChange,
}: {
  label: string;
  checked: boolean;
  disabled: boolean;
  onChange: (checked: boolean) => void;
}) {
  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      aria-label={label}
      disabled={disabled}
      onClick={() => onChange(!checked)}
      className="inline-flex h-5 w-9 items-center rounded-full bg-edge p-0.5 align-middle aria-checked:bg-accent-strong disabled:opacity-50"
    >
      <span className={join('size-4 rounded-full bg-white transition-transform', checked ? 'translate-x-4' : undefined)} />
    </button>
  );
}

export function Card({ title, hint, actions, children }: { title: string; hint?: string; actions?: ReactNode; children: ReactNode }) {
  return (
    <section className="rounded-lg border border-line bg-surface">
      <header className="flex flex-wrap items-center justify-between gap-3 px-4 py-3">
        <div>
          <h2 className="font-semibold">{title}</h2>
          {hint && <p className="text-xs text-muted">{hint}</p>}
        </div>
        {actions}
      </header>
      {children}
    </section>
  );
}

const CONTROL = 'rounded-md border border-line bg-plane px-2.5 py-1.5 text-ink placeholder:text-muted/70';

export const Input = ({ className, ...props }: ComponentProps<'input'>) => (
  <input className={join(CONTROL, className)} {...props} />
);

export const Select = ({ className, ...props }: ComponentProps<'select'>) => (
  <select className={join(CONTROL, className)} {...props} />
);

export function Field({ label, hint, children }: { label: string; hint?: string; children: ReactNode }) {
  return (
    <label className="flex flex-col gap-1">
      <span className="text-xs text-muted">{label}</span>
      {children}
      {hint && <span className="text-xs text-muted">{hint}</span>}
    </label>
  );
}

export function FormRow({ onSubmit, children }: { onSubmit: (form: FormData) => void; children: ReactNode }) {
  return (
    <form
      className="flex flex-wrap items-end gap-3 border-t border-line bg-raised/40 px-4 py-3"
      onSubmit={(event) => {
        event.preventDefault();
        onSubmit(new FormData(event.currentTarget));
      }}
    >
      {children}
    </form>
  );
}

export const textOf = (form: FormData, name: string) => String(form.get(name) ?? '').trim();

export function ErrorNote({ children }: { children?: string }) {
  return (
    children && (
      <p role="alert" className="mx-4 mb-3 rounded-md border border-critical/50 bg-critical/10 px-3 py-2 text-critical-ink">
        {children}
      </p>
    )
  );
}

export function Table({ columns, empty, children }: { columns: string[]; empty?: string; children: ReactNode }) {
  return (
    <div className="overflow-x-auto">
      <table className="w-full text-left">
        <thead className="border-y border-line text-xs text-muted">
          <tr>
            {columns.map((column, index) => (
              <th key={index} scope="col" className="px-3 py-2 font-medium whitespace-nowrap first:pl-4 last:pr-4">
                {column}
              </th>
            ))}
          </tr>
        </thead>
        <tbody className="divide-y divide-line">
          {empty ? (
            <tr>
              <td colSpan={columns.length} className="px-4 py-8 text-center text-muted">
                {empty}
              </td>
            </tr>
          ) : (
            children
          )}
        </tbody>
      </table>
    </div>
  );
}

export const Cell = ({ className, ...props }: ComponentProps<'td'>) => (
  <td className={join('px-3 py-2 whitespace-nowrap tabular-nums first:pl-4 last:pr-4', className)} {...props} />
);

const BADGE_STYLES = {
  good: 'border-good/50 bg-good/10',
  warning: 'border-warning/50 bg-warning/10',
  critical: 'border-critical/60 bg-critical/15',
  neutral: 'border-edge bg-raised text-muted',
};

export const Badge = ({ tone, children }: { tone: keyof typeof BADGE_STYLES; children: ReactNode }) => (
  <span className={join('inline-flex items-center gap-1.5 rounded-full border px-2 py-0.5 text-xs tabular-nums', BADGE_STYLES[tone])}>
    {children}
  </span>
);

/** The symbol differs per state, so the badge does not rely on colour. */
export function StatusBadge({ status, cooldownSeconds }: { status: KeyStatus; cooldownSeconds: number | null }) {
  switch (status) {
    case 'Active':
      return <Badge tone="good"><span aria-hidden className="text-good">●</span>Active</Badge>;
    case 'Cooldown':
      return <Badge tone="warning"><span aria-hidden className="text-warning">◐</span>Cooldown {cooldownSeconds} s</Badge>;
    default:
      return <Badge tone="neutral"><span aria-hidden>○</span>{status}</Badge>;
  }
}
