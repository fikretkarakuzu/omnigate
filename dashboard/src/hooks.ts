import { createContext, useCallback, useContext, useEffect, useReducer, useState, useSyncExternalStore } from 'react';
import { messageOf, type AdminApi } from './api';

export const ApiContext = createContext<AdminApi | null>(null);

export function useApi(): AdminApi {
  const api = useContext(ApiContext);
  if (!api) {
    throw new Error('useApi needs an ApiContext.');
  }
  return api;
}

type Load<T> = (signal: AbortSignal) => Promise<T>;

/**
 * Loads data now and then every `intervalMs`, or only once when that is null. While a new `load` is pending the
 * previous data stays, marked as stale. `load` must be memoised.
 */
export function usePolling<T>(load: Load<T>, intervalMs: number | null) {
  const [state, setState] = useState<{ data?: T; source?: Load<T>; error?: string }>({});
  const [version, refresh] = useReducer((n: number) => n + 1, 0);

  useEffect(() => {
    const controller = new AbortController();
    let timer: number | undefined;

    async function poll() {
      try {
        const data = await load(controller.signal);
        if (!controller.signal.aborted) {
          setState({ data, source: load });
        }
      } catch (error) {
        if (!controller.signal.aborted) {
          setState((previous) => ({ ...previous, error: messageOf(error) }));
        }
      }
      schedule();
    }

    function schedule() {
      if (intervalMs !== null && !controller.signal.aborted) {
        // A hidden tab keeps checking whether it is visible again, but leaves the gateway alone.
        timer = window.setTimeout(() => (document.hidden ? schedule() : void poll()), intervalMs);
      }
    }

    void poll();
    return () => {
      controller.abort();
      window.clearTimeout(timer);
    };
  }, [load, intervalMs, version]);

  return { data: state.data, error: state.error, isStale: state.source !== load, refresh };
}

/** Runs user actions one at a time and keeps the message of the last failure. */
export function useAction() {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();

  /** Resolves to whether the action succeeded. */
  const run = useCallback(async (action: () => Promise<unknown>) => {
    setBusy(true);
    setError(undefined);
    try {
      await action();
      return true;
    } catch (failure) {
      setError(messageOf(failure));
      return false;
    } finally {
      setBusy(false);
    }
  }, []);

  return { busy, error, run };
}

const subscribeToHash = (onChange: () => void) => {
  window.addEventListener('hashchange', onChange);
  return () => window.removeEventListener('hashchange', onChange);
};

export const useHash = () => useSyncExternalStore(subscribeToHash, () => window.location.hash);
