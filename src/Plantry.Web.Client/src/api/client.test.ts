import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError, apiFetch, setCsrfToken } from './client';

describe('apiFetch', () => {
  afterEach(() => {
    setCsrfToken(null);
    vi.restoreAllMocks();
  });

  it('attaches X-CSRF-TOKEN on mutating requests and omits it on GET', async () => {
    setCsrfToken('test-csrf-token');
    const fetchMock = vi.fn().mockImplementation(() =>
      Promise.resolve(new Response(JSON.stringify({ ok: true }), { status: 200 })),
    );
    vi.stubGlobal('fetch', fetchMock);

    await apiFetch('/api/v1/shell/nav-status');
    const getInit = fetchMock.mock.calls[0]?.[1] as RequestInit;
    expect(new Headers(getInit.headers).get('X-CSRF-TOKEN')).toBeNull();

    await apiFetch('/api/v1/auth/logout', { method: 'POST' });
    const postInit = fetchMock.mock.calls[1]?.[1] as RequestInit;
    expect(new Headers(postInit.headers).get('X-CSRF-TOKEN')).toBe('test-csrf-token');
    expect(postInit.credentials).toBe('same-origin');
  });

  it('parses RFC 9457 ProblemDetails into ApiError', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        new Response(
          JSON.stringify({
            title: 'Invalid credentials',
            status: 401,
            detail: 'Invalid email or password.',
            errorCode: 'invalid_credentials',
          }),
          { status: 401, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    );

    await expect(
      apiFetch('/api/v1/auth/login', { method: 'POST', body: '{}' }),
    ).rejects.toMatchObject({
      name: 'ApiError',
      status: 401,
      errorCode: 'invalid_credentials',
      message: 'Invalid email or password.',
    } satisfies Partial<ApiError>);
  });
});
