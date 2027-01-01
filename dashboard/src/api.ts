export const PROVIDERS = ['Mock', 'OpenAI', 'Groq', 'Gemini'] as const;
export type Provider = (typeof PROVIDERS)[number];

export type KeyStatus = 'Active' | 'Cooldown' | 'Disabled' | 'Deleted';

export interface ClientKey {
  id: string;
  name: string;
  keyPrefix: string;
  requestsPerMinute: number;
  isActive: boolean;
  createdAt: string;
  expiresAt: string | null;
}

export interface ProviderKey {
  id: string;
  name: string;
  provider: Provider;
  baseUrl: string | null;
  weight: number;
  isEnabled: boolean;
  status: KeyStatus;
  cooldownSeconds: number | null;
  createdAt: string;
}

export interface RoutingRule {
  id: string;
  model: string;
  provider: Provider;
  upstreamModel: string | null;
  priority: number;
  isEnabled: boolean;
  createdAt: string;
}

export interface KeyUsage {
  id: string;
  name: string | null;
  status: KeyStatus;
  cooldownSeconds: number | null;
  requests: number;
  errors: number;
  p95LatencyMs: number | null;
  promptTokens: number;
  completionTokens: number;
}

export interface ProviderUsage {
  provider: Provider;
  requests: number;
  errors: number;
  promptTokens: number;
  completionTokens: number;
  keys: KeyUsage[];
}

export interface Stats {
  since: string;
  totalRequests: number;
  cacheHits: number;
  cacheHitRate: number;
  errors: number;
  errorRate: number;
  p95LatencyMs: number | null;
  providers: ProviderUsage[];
}

export interface RequestLog {
  id: string;
  createdAt: string;
  model: string | null;
  statusCode: number;
  latencyMs: number;
  isStreaming: boolean;
  isCacheHit: boolean;
  upstreamAttempts: number;
  promptTokens: number | null;
  completionTokens: number | null;
  errorMessage: string | null;
  clientApiKeyId: string;
  clientKeyName: string | null;
  provider: Provider | null;
  providerKeyId: string | null;
  providerKeyName: string | null;
}

export interface LogPage {
  page: number;
  pageSize: number;
  total: number;
  items: RequestLog[];
}

export class ApiError extends Error {
  readonly status: number;

  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

/** Calls the admin API with the given key. `onUnauthorized` runs when the gateway no longer accepts it. */
export function createAdminApi(adminKey: string, onUnauthorized: () => void) {
  async function send<T>(method: string, path: string, body?: object, signal?: AbortSignal): Promise<T> {
    const headers: Record<string, string> = { 'X-Admin-Key': adminKey };
    if (body) {
      headers['Content-Type'] = 'application/json';
    }

    let response: Response;
    try {
      response = await fetch(`/admin${path}`, { method, headers, body: body && JSON.stringify(body), signal });
    } catch (error) {
      if (signal?.aborted) {
        throw error;
      }
      throw new ApiError(0, 'The gateway cannot be reached.');
    }

    if (response.status === 401) {
      onUnauthorized();
    }
    if (!response.ok) {
      throw new ApiError(response.status, await describeFailure(response));
    }
    return response.status === 204 ? (undefined as T) : ((await response.json()) as T);
  }

  return {
    stats: (hours: number, signal?: AbortSignal) => send<Stats>('GET', `/stats?hours=${hours}`, undefined, signal),
    logs: (query: URLSearchParams, signal?: AbortSignal) => send<LogPage>('GET', `/logs?${query}`, undefined, signal),
    keys: (signal?: AbortSignal) =>
      send<{ clientKeys: ClientKey[]; providerKeys: ProviderKey[] }>('GET', '/keys', undefined, signal),
    createClientKey: (input: { name: string; requestsPerMinute: number; expiresAt?: string }) =>
      send<{ key: string; clientKey: ClientKey }>('POST', '/keys/client', input),
    setClientKeyActive: (id: string, isActive: boolean) => send('PATCH', `/keys/client/${id}`, { isActive }),
    deleteClientKey: (id: string) => send('DELETE', `/keys/client/${id}`),
    createProviderKey: (input: { name: string; provider: Provider; apiKey: string; baseUrl?: string; weight: number }) =>
      send<ProviderKey>('POST', '/keys/provider', input),
    setProviderKeyEnabled: (id: string, isEnabled: boolean) => send('PATCH', `/keys/provider/${id}`, { isEnabled }),
    deleteProviderKey: (id: string) => send('DELETE', `/keys/provider/${id}`),
    routingRules: (signal?: AbortSignal) =>
      send<{ routingRules: RoutingRule[] }>('GET', '/routing-rules', undefined, signal),
    createRoutingRule: (input: Pick<RoutingRule, 'model' | 'provider' | 'priority'> & { upstreamModel: string }) =>
      send<RoutingRule>('POST', '/routing-rules', input),
    updateRoutingRule: (
      id: string,
      change: Partial<Pick<RoutingRule, 'model' | 'provider' | 'priority' | 'isEnabled'> & { upstreamModel: string }>,
    ) => send<RoutingRule>('PATCH', `/routing-rules/${id}`, change),
    deleteRoutingRule: (id: string) => send('DELETE', `/routing-rules/${id}`),
  };
}

export type AdminApi = ReturnType<typeof createAdminApi>;

/** Failures are problem details, except when a proxy in front of the gateway answers. */
async function describeFailure(response: Response): Promise<string> {
  try {
    const problem = (await response.json()) as { title?: string; detail?: string; errors?: Record<string, string[]> };
    if (problem.errors) {
      return Object.entries(problem.errors)
        .map(([field, messages]) => `${field}: ${messages.join(' ')}`)
        .join(' ');
    }
    return problem.detail ?? problem.title ?? `The gateway answered ${response.status}.`;
  } catch {
    return response.status >= 500
      ? `The gateway cannot be reached (${response.status}).`
      : `The gateway answered ${response.status}.`;
  }
}

export const messageOf = (error: unknown) => (error instanceof Error ? error.message : String(error));
