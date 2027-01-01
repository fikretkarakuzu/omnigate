import { useState } from 'react';
import { ApiError, createAdminApi } from '../api';
import { useAction } from '../hooks';
import { Button, ErrorNote, Field, Input } from './ui';

// The public default from appsettings.Development.json and docker-compose.yml. Useless against a real deployment.
const DEV_KEY = 'dev-admin-key-for-local-use-only-0000';
const isLocal = ['localhost', '127.0.0.1', '[::1]'].includes(window.location.hostname);

export function SignIn({ notice, onSignIn }: { notice?: string; onSignIn: (adminKey: string) => void }) {
  const [adminKey, setAdminKey] = useState('');
  const { busy, error, run } = useAction();

  async function verify(key: string) {
    // Anything else cannot be sent in a header, so it cannot be the key either.
    if (!/^[\x21-\x7e]+$/.test(key)) {
      throw new ApiError(401, 'This admin key is not valid.');
    }
    let rejected = false;
    try {
      await createAdminApi(key, () => (rejected = true)).routingRules();
    } catch (failure) {
      throw rejected ? new ApiError(401, 'This admin key is not valid.') : failure;
    }
    onSignIn(key);
  }

  return (
    <main className="mx-auto flex min-h-screen max-w-sm flex-col justify-center px-4">
      <div className="rounded-lg border border-line bg-surface py-5">
        <div className="mb-4 flex items-center gap-3 px-4">
          <img src="/favicon.svg" alt="" className="size-8" />
          <div>
            <h1 className="font-semibold">OmniGate Ops</h1>
            <p className="text-xs text-muted">Enter the gateway's admin key.</p>
          </div>
        </div>
        <ErrorNote>{error ?? notice}</ErrorNote>
        <form
          className="flex flex-col gap-3 px-4"
          onSubmit={(event) => {
            event.preventDefault();
            void run(() => verify(adminKey.trim()));
          }}
        >
          <Field label="Admin key (X-Admin-Key)" hint="Kept in this browser tab only.">
            <Input
              type="password"
              autoComplete="off"
              autoFocus
              required
              value={adminKey}
              onChange={(event) => setAdminKey(event.target.value)}
            />
          </Field>
          <Button type="submit" variant="primary" disabled={busy}>
            {busy ? 'Checking…' : 'Open dashboard'}
          </Button>
          {isLocal && (
            <button type="button" className="text-xs text-accent hover:underline" onClick={() => setAdminKey(DEV_KEY)}>
              Local stack? Fill in the development key
            </button>
          )}
        </form>
      </div>
    </main>
  );
}
