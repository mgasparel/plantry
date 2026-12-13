import type { components } from './schema';

export type SessionResponse = components['schemas']['SessionResponse'];
export type SessionUser = components['schemas']['SessionUserDto'];
export type SessionHousehold = components['schemas']['SessionHouseholdDto'];
export type LoginRequest = components['schemas']['LoginRequest'];
export type RegisterRequest = components['schemas']['RegisterRequest'];
export type InviteValidationResponse = components['schemas']['InviteValidationResponse'];
export type JoinRequest = components['schemas']['JoinRequest'];
export type ShellNavStatusResponse = components['schemas']['ShellNavStatusResponse'];

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  errorCode?: string;
  errors?: Record<string, string[]>;
  [key: string]: unknown;
}

export class ApiError extends Error {
  readonly status: number;
  readonly errorCode?: string;
  readonly detail?: string;
  readonly errors?: Record<string, string[]>;
  readonly problem?: ProblemDetails;

  constructor(status: number, problem?: ProblemDetails) {
    super(problem?.detail || problem?.title || `Request failed (${status})`);
    this.name = 'ApiError';
    this.status = status;
    this.errorCode = problem?.errorCode;
    this.detail = problem?.detail;
    this.errors = problem?.errors;
    this.problem = problem;
  }
}

let inMemoryCsrfToken: string | null = null;

export function setCsrfToken(token: string | null): void {
  inMemoryCsrfToken = token && token.length > 0 ? token : null;
}

function readXsrfCookie(): string | null {
  if (typeof document === 'undefined') return null;
  const match = document.cookie
    .split('; ')
    .find((part) => part.startsWith('XSRF-TOKEN='));
  return match ? decodeURIComponent(match.slice('XSRF-TOKEN='.length)) : null;
}

export function getCsrfToken(): string | null {
  return inMemoryCsrfToken ?? readXsrfCookie();
}

const SAFE_METHODS = new Set(['GET', 'HEAD', 'OPTIONS', 'TRACE']);

export async function apiFetch<T>(
  path: string,
  init: RequestInit = {},
): Promise<T> {
  const method = (init.method ?? 'GET').toUpperCase();
  const headers = new Headers(init.headers);

  if (!headers.has('Accept')) {
    headers.set('Accept', 'application/json');
  }

  if (init.body && !(init.body instanceof FormData) && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  if (!SAFE_METHODS.has(method)) {
    const token = getCsrfToken();
    if (token) {
      headers.set('X-CSRF-TOKEN', token);
    }
  }

  const response = await fetch(path, {
    ...init,
    method,
    headers,
    credentials: 'same-origin',
  });

  if (!response.ok) {
    let problem: ProblemDetails | undefined;
    try {
      problem = (await response.json()) as ProblemDetails;
    } catch {
      // Non-JSON error body
    }
    throw new ApiError(response.status, problem);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return (await response.json()) as T;
}

export const authApi = {
  async getSession(): Promise<SessionResponse> {
    const res = await apiFetch<SessionResponse>('/api/v1/auth/session');
    setCsrfToken(res.csrfToken);
    return res;
  },
  async login(body: LoginRequest): Promise<SessionResponse> {
    const res = await apiFetch<SessionResponse>('/api/v1/auth/login', {
      method: 'POST',
      body: JSON.stringify(body),
    });
    setCsrfToken(res.csrfToken);
    return res;
  },
  async register(body: RegisterRequest): Promise<SessionResponse> {
    const res = await apiFetch<SessionResponse>('/api/v1/auth/register', {
      method: 'POST',
      body: JSON.stringify(body),
    });
    setCsrfToken(res.csrfToken);
    return res;
  },
  async logout(): Promise<void> {
    await apiFetch<void>('/api/v1/auth/logout', { method: 'POST' });
    setCsrfToken(null);
  },
  validateInvite(token: string): Promise<InviteValidationResponse> {
    return apiFetch<InviteValidationResponse>(
      `/api/v1/auth/invites/${encodeURIComponent(token)}`,
    );
  },
  async join(body: JoinRequest): Promise<SessionResponse> {
    const res = await apiFetch<SessionResponse>('/api/v1/auth/join', {
      method: 'POST',
      body: JSON.stringify(body),
    });
    setCsrfToken(res.csrfToken);
    return res;
  },
};

export const shellApi = {
  getNavStatus(): Promise<ShellNavStatusResponse> {
    return apiFetch<ShellNavStatusResponse>('/api/v1/shell/nav-status');
  },
};
