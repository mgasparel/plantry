import { fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthProvider } from '../auth/AuthContext';
import { LoginPage, localReturnPath } from './LoginPage';

describe('LoginPage', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('displays server ProblemDetails error on invalid credentials', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        if (url.includes('/api/v1/auth/session')) {
          return new Response(
            JSON.stringify({
              authenticated: false,
              user: null,
              household: null,
              csrfToken: 'tok-123',
              isDevelopment: false,
            }),
            { status: 200 },
          );
        }
        if (url.includes('/api/v1/auth/login')) {
          return new Response(
            JSON.stringify({
              title: 'Invalid credentials',
              status: 401,
              detail: 'Invalid email or password.',
              errorCode: 'invalid_credentials',
            }),
            { status: 401, headers: { 'Content-Type': 'application/problem+json' } },
          );
        }
        return new Response('{}', { status: 404 });
      }),
    );

    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={qc}>
        <MemoryRouter initialEntries={['/login']}>
          <AuthProvider>
            <Routes>
              <Route path="/login" element={<LoginPage />} />
            </Routes>
          </AuthProvider>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    fireEvent.change(screen.getByLabelText(/Email/i), { target: { value: 'demo@plantry.dev' } });
    fireEvent.change(screen.getByLabelText(/Password/i), { target: { value: 'wrongpass' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Invalid email or password.');
  });
});

describe('safe login destinations', () => {
  it.each(['//other.example', '/\\other.example', '/x/..//other.example', '/\t/other.example', 'https://other.example', '/Account/Login', '/app/login'])('rejects %s', value => {
    expect(localReturnPath(value)).toBe('/today');
  });

  it.each(['/MealPlan?week=2026-06-15#dinner', '/app/settings?tab=1#profile', '/recipes'])('preserves %s', value => {
    expect(localReturnPath(value)).toBe(value);
  });
});
