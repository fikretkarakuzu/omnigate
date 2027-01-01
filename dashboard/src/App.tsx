import { useCallback, useMemo, useState, type ComponentType } from 'react';
import { createAdminApi } from './api';
import { SignIn } from './components/SignIn';
import { Button } from './components/ui';
import { ApiContext, useHash } from './hooks';
import { KeysAndRouting } from './views/KeysAndRouting';
import { Logs } from './views/Logs';
import { Overview } from './views/Overview';

// sessionStorage: survives a reload but not the tab, and is never sent anywhere by the browser itself.
const STORAGE_KEY = 'omnigate.adminKey';

const VIEWS: { hash: string; title: string; View: ComponentType }[] = [
  { hash: '#/overview', title: 'Overview', View: Overview },
  { hash: '#/keys', title: 'Keys & Routing', View: KeysAndRouting },
  { hash: '#/logs', title: 'Request Logs', View: Logs },
];

export function App() {
  const [adminKey, setAdminKey] = useState(() => sessionStorage.getItem(STORAGE_KEY));
  const [notice, setNotice] = useState<string>();

  const signOut = useCallback((reason?: string) => {
    sessionStorage.removeItem(STORAGE_KEY);
    setAdminKey(null);
    setNotice(reason);
  }, []);

  const api = useMemo(
    () => adminKey && createAdminApi(adminKey, () => signOut('The gateway no longer accepts this admin key.')),
    [adminKey, signOut],
  );

  const hash = useHash();
  const current = VIEWS.find((view) => view.hash === hash) ?? VIEWS[0]!;

  if (!api) {
    return (
      <SignIn
        notice={notice}
        onSignIn={(key) => {
          sessionStorage.setItem(STORAGE_KEY, key);
          setAdminKey(key);
        }}
      />
    );
  }

  return (
    <ApiContext value={api}>
      <header className="sticky top-0 z-10 border-b border-line bg-plane">
        <div className="mx-auto flex max-w-6xl flex-wrap items-center gap-x-6 gap-y-2 px-4 py-3">
          <span className="flex items-center gap-2 font-semibold">
            <img src="/favicon.svg" alt="" className="size-6" />
            OmniGate
          </span>
          <nav className="flex gap-1">
            {VIEWS.map(({ hash, title }) => (
              <a
                key={hash}
                href={hash}
                aria-current={hash === current.hash ? 'page' : undefined}
                className="rounded-md px-3 py-1.5 text-muted hover:text-ink aria-[current=page]:bg-raised aria-[current=page]:text-ink"
              >
                {title}
              </a>
            ))}
          </nav>
          <div className="ml-auto">
            <Button onClick={() => signOut()}>Sign out</Button>
          </div>
        </div>
      </header>
      <main className="mx-auto max-w-6xl space-y-6 px-4 py-6">
        <current.View />
      </main>
    </ApiContext>
  );
}
