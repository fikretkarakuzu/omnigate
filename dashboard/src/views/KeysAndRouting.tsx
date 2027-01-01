import { useCallback, useState } from 'react';
import { PROVIDERS, type ClientKey, type Provider, type ProviderKey, type RoutingRule } from '../api';
import {
  Button, Card, Cell, DeleteButton, ErrorNote, Field, FormRow, Input, Select, StatusBadge, Table, textOf, Toggle,
} from '../components/ui';
import { formatDate, formatDateTime } from '../format';
import { useAction, useApi, usePolling } from '../hooks';

export function KeysAndRouting() {
  const api = useApi();
  const load = useCallback(
    async (signal: AbortSignal) => {
      const [keys, rules] = await Promise.all([api.keys(signal), api.routingRules(signal)]);
      return { ...keys, ...rules };
    },
    [api],
  );
  // Short enough to watch a cooldown run down.
  const { data, error, refresh } = usePolling(load, 2000);

  return (
    <>
      <h1 className="text-lg font-semibold">Keys & Routing</h1>
      <ErrorNote>{error}</ErrorNote>
      {data && (
        <>
          <ProviderKeys keys={data.providerKeys} refresh={refresh} />
          <RoutingRules rules={data.routingRules} providerKeys={data.providerKeys} refresh={refresh} />
          <ClientKeys keys={data.clientKeys} refresh={refresh} />
        </>
      )}
    </>
  );
}

/** Runs an action, then reloads the tables. */
function useMutation(refresh: () => void) {
  const { busy, error, run } = useAction();
  const mutate = async (action: () => Promise<unknown>) => {
    const succeeded = await run(action);
    refresh();
    return succeeded;
  };
  return { busy, error, mutate };
}

const ProviderSelect = ({ value, onChange }: { value: Provider; onChange: (provider: Provider) => void }) => (
  <Select name="provider" value={value} onChange={(event) => onChange(event.target.value as Provider)}>
    {PROVIDERS.map((provider) => (
      <option key={provider}>{provider}</option>
    ))}
  </Select>
);

function ProviderKeys({ keys, refresh }: { keys: ProviderKey[]; refresh: () => void }) {
  const api = useApi();
  const { busy, error, mutate } = useMutation(refresh);
  const [adding, setAdding] = useState(false);
  const [provider, setProvider] = useState<Provider>('OpenAI');

  const add = async (form: FormData) => {
    const created = await mutate(() =>
      api.createProviderKey({
        name: textOf(form, 'name'),
        provider,
        apiKey: textOf(form, 'apiKey'),
        baseUrl: textOf(form, 'baseUrl') || undefined,
        weight: Number(textOf(form, 'weight')),
      }),
    );
    if (created) {
      setAdding(false);
    }
  };

  return (
    <Card
      title="Provider key pool"
      hint="Keys of one provider share its traffic by weight. A key that answers 429 or 5xx rests, then returns by itself."
      actions={<Button onClick={() => setAdding(!adding)}>{adding ? 'Cancel' : 'Add provider key'}</Button>}
    >
      <ErrorNote>{error}</ErrorNote>
      {adding && (
        <FormRow onSubmit={add}>
          <Field label="Provider">
            <ProviderSelect value={provider} onChange={setProvider} />
          </Field>
          <Field label="Name">
            <Input name="name" required maxLength={128} placeholder={`${provider.toLowerCase()}-1`} />
          </Field>
          <Field label="API key">
            <Input
              name="apiKey"
              type="password"
              autoComplete="off"
              required
              placeholder={provider === 'Mock' ? 'Any value' : 'Stored encrypted'}
            />
          </Field>
          <Field label="Base URL">
            <Input name="baseUrl" type="url" placeholder="Provider's default" />
          </Field>
          <Field label="Weight">
            <Input name="weight" type="number" min={1} defaultValue={1} required className="w-20" />
          </Field>
          <Button type="submit" variant="primary" disabled={busy}>
            Add
          </Button>
          {provider === 'Mock' && (
            <p className="w-full text-xs text-muted">
              A mock key whose name ends in -429 or -500 always fails that way. Use one to watch a failover.
            </p>
          )}
        </FormRow>
      )}
      <Table
        columns={['Name', 'Provider', 'Status', 'Weight', 'Base URL', 'Enabled', '']}
        empty={keys.length === 0 ? 'No provider keys yet.' : undefined}
      >
        {keys.map((key) => (
          <tr key={key.id}>
            <Cell className="font-medium">{key.name}</Cell>
            <Cell>{key.provider}</Cell>
            <Cell>
              <StatusBadge status={key.status} cooldownSeconds={key.cooldownSeconds} />
            </Cell>
            <Cell>{key.weight}</Cell>
            <Cell className="max-w-64 truncate text-muted" title={key.baseUrl ?? undefined}>
              {key.baseUrl ?? 'Default'}
            </Cell>
            <Cell>
              <Toggle
                label={`Enable ${key.name}`}
                checked={key.isEnabled}
                disabled={busy}
                onChange={(isEnabled) => mutate(() => api.setProviderKeyEnabled(key.id, isEnabled))}
              />
            </Cell>
            <Cell className="text-right">
              <DeleteButton label={key.name} disabled={busy} onConfirm={() => mutate(() => api.deleteProviderKey(key.id))} />
            </Cell>
          </tr>
        ))}
      </Table>
    </Card>
  );
}

function RoutingRules({
  rules,
  providerKeys,
  refresh,
}: {
  rules: RoutingRule[];
  providerKeys: ProviderKey[];
  refresh: () => void;
}) {
  const api = useApi();
  const { busy, error, mutate } = useMutation(refresh);
  const [editing, setEditing] = useState<RoutingRule | 'new'>();
  const usable = new Set(providerKeys.filter((key) => key.isEnabled).map((key) => key.provider));

  return (
    <Card
      title="Routing rules"
      hint="A model is served by its rule with the lowest priority number. Its other rules are fallbacks."
      actions={
        <Button onClick={() => setEditing(editing ? undefined : 'new')}>{editing ? 'Cancel' : 'Add routing rule'}</Button>
      }
    >
      <ErrorNote>{error}</ErrorNote>
      {editing && (
        <RuleForm
          key={editing === 'new' ? 'new' : editing.id}
          rule={editing === 'new' ? undefined : editing}
          rules={rules}
          busy={busy}
          onSave={async (input) => {
            const saved = await mutate(() =>
              editing === 'new' ? api.createRoutingRule(input) : api.updateRoutingRule(editing.id, input),
            );
            if (saved) {
              setEditing(undefined);
            }
          }}
        />
      )}
      <Table
        columns={['Model', 'Priority', 'Provider', 'Upstream model', 'Enabled', '']}
        empty={rules.length === 0 ? 'No routing rules yet, so clients cannot use any model.' : undefined}
      >
        {rules.map((rule) => (
          <tr key={rule.id}>
            <Cell className="font-medium">{rule.model}</Cell>
            <Cell>{rule.priority}</Cell>
            <Cell>
              {rule.provider}
              {!usable.has(rule.provider) && <span className="ml-2 text-xs text-warning">⚠ no enabled key</span>}
            </Cell>
            <Cell className={rule.upstreamModel ? undefined : 'text-muted'}>{rule.upstreamModel ?? 'Same name'}</Cell>
            <Cell>
              <Toggle
                label={`Enable ${rule.model}, priority ${rule.priority}`}
                checked={rule.isEnabled}
                disabled={busy}
                onChange={(isEnabled) => mutate(() => api.updateRoutingRule(rule.id, { isEnabled }))}
              />
            </Cell>
            <Cell className="space-x-2 text-right">
              <Button aria-label={`Edit ${rule.model}, priority ${rule.priority}`} onClick={() => setEditing(rule)}>
                Edit
              </Button>
              <DeleteButton
                label={`${rule.model}, priority ${rule.priority}`}
                disabled={busy}
                onConfirm={() => mutate(() => api.deleteRoutingRule(rule.id))}
              />
            </Cell>
          </tr>
        ))}
      </Table>
    </Card>
  );
}

function RuleForm({
  rule,
  rules,
  busy,
  onSave,
}: {
  rule?: RoutingRule;
  rules: RoutingRule[];
  busy: boolean;
  onSave: (input: { model: string; provider: Provider; upstreamModel: string; priority: number }) => void;
}) {
  const [provider, setProvider] = useState<Provider>(rule?.provider ?? 'OpenAI');

  const save = (form: FormData) => {
    const model = textOf(form, 'model');
    const priority = textOf(form, 'priority');
    // Without a priority, the rule goes to the end of the model's fallback chain.
    const next = Math.max(-1, ...rules.filter((r) => r.model === model && r.id !== rule?.id).map((r) => r.priority)) + 1;
    onSave({ model, provider, upstreamModel: textOf(form, 'upstreamModel'), priority: priority ? Number(priority) : next });
  };

  return (
    <FormRow onSubmit={save}>
      <Field label="Model clients ask for">
        <Input name="model" required maxLength={128} defaultValue={rule?.model} placeholder="gpt-4o-mini" />
      </Field>
      <Field label="Provider">
        <ProviderSelect value={provider} onChange={setProvider} />
      </Field>
      <Field label="Upstream model">
        <Input name="upstreamModel" maxLength={128} defaultValue={rule?.upstreamModel ?? ''} placeholder="Same name" />
      </Field>
      <Field label="Priority">
        <Input name="priority" type="number" min={0} defaultValue={rule?.priority} placeholder="Last" className="w-20" />
      </Field>
      <Button type="submit" variant="primary" disabled={busy}>
        {rule ? 'Save' : 'Add'}
      </Button>
    </FormRow>
  );
}

function ClientKeys({ keys, refresh }: { keys: ClientKey[]; refresh: () => void }) {
  const api = useApi();
  const { busy, error, mutate } = useMutation(refresh);
  const [adding, setAdding] = useState(false);
  const [issued, setIssued] = useState<{ name: string; secret: string }>();

  const add = async (form: FormData) => {
    const expiresAt = textOf(form, 'expiresAt');
    const created = await mutate(async () => {
      const { key, clientKey } = await api.createClientKey({
        name: textOf(form, 'name'),
        requestsPerMinute: Number(textOf(form, 'requestsPerMinute')),
        expiresAt: expiresAt ? new Date(expiresAt).toISOString() : undefined,
      });
      setIssued({ name: clientKey.name, secret: key });
    });
    if (created) {
      setAdding(false);
    }
  };

  return (
    <Card
      title="Client API keys"
      hint="What applications use as their OpenAI API key. Only a hash is stored."
      actions={<Button onClick={() => setAdding(!adding)}>{adding ? 'Cancel' : 'Issue client key'}</Button>}
    >
      <ErrorNote>{error}</ErrorNote>
      {adding && (
        <FormRow onSubmit={add}>
          <Field label="Name">
            <Input name="name" required maxLength={128} placeholder="team-a" />
          </Field>
          <Field label="Requests per minute">
            <Input name="requestsPerMinute" type="number" min={1} defaultValue={60} required className="w-28" />
          </Field>
          <Field label="Expires (optional)">
            <Input name="expiresAt" type="datetime-local" />
          </Field>
          <Button type="submit" variant="primary" disabled={busy}>
            Issue
          </Button>
        </FormRow>
      )}
      {issued && <IssuedKey key={issued.secret} {...issued} onDismiss={() => setIssued(undefined)} />}
      <Table
        columns={['Name', 'Key', 'Requests / min', 'Created', 'Expires', 'Enabled', '']}
        empty={keys.length === 0 ? 'No client keys yet.' : undefined}
      >
        {keys.map((key) => (
          <tr key={key.id}>
            <Cell className="font-medium">{key.name}</Cell>
            <Cell className="font-mono text-xs text-muted">{key.keyPrefix}…</Cell>
            <Cell>{key.requestsPerMinute}</Cell>
            <Cell className="text-muted">{formatDate(key.createdAt)}</Cell>
            <Cell className="text-muted">
              {key.expiresAt === null ? 'Never' : formatDateTime(key.expiresAt)}
              {key.expiresAt !== null && Date.parse(key.expiresAt) <= Date.now() && (
                <span className="ml-2 text-xs text-warning">⚠ expired</span>
              )}
            </Cell>
            <Cell>
              <Toggle
                label={`Enable ${key.name}`}
                checked={key.isActive}
                disabled={busy}
                onChange={(isActive) => mutate(() => api.setClientKeyActive(key.id, isActive))}
              />
            </Cell>
            <Cell className="text-right">
              <DeleteButton label={key.name} disabled={busy} onConfirm={() => mutate(() => api.deleteClientKey(key.id))} />
            </Cell>
          </tr>
        ))}
      </Table>
    </Card>
  );
}

function IssuedKey({ name, secret, onDismiss }: { name: string; secret: string; onDismiss: () => void }) {
  const [copied, setCopied] = useState(false);
  const { error, run } = useAction();

  return (
    <div className="border-t border-line bg-good/10 px-4 py-3" role="status">
      <p className="mb-2">
        Key for <strong>{name}</strong>. Copy it now: it cannot be shown again.
      </p>
      <div className="flex flex-wrap gap-2">
        <Input
          readOnly
          aria-label="New client key"
          value={secret}
          onFocus={(event) => event.target.select()}
          className="min-w-64 flex-1 font-mono text-xs"
        />
        <Button
          variant="primary"
          onClick={() =>
            run(async () => {
              // Missing when the page is served over plain HTTP from another machine.
              if (!navigator.clipboard) {
                throw new Error('The browser does not allow copying here. Select the key and copy it by hand.');
              }
              await navigator.clipboard.writeText(secret);
              setCopied(true);
            })
          }
        >
          {copied ? 'Copied' : 'Copy'}
        </Button>
        <Button onClick={onDismiss}>Done</Button>
      </div>
      {error && <p className="mt-2 text-critical-ink">{error}</p>}
    </div>
  );
}
