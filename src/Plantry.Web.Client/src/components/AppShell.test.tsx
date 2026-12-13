import { fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AuthProvider } from '../auth/AuthContext';
import { AppShell } from './AppShell';

describe('AppShell', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('renders Tidy Up badge and links mobile Quick-Add Count stock to /pantry/take-stock', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        if (url.includes('/api/v1/auth/session')) {
          return new Response(
            JSON.stringify({
              authenticated: true,
              user: { id: 'u1', email: 'demo@plantry.dev', displayName: 'Demo' },
              household: { id: 'h1', name: 'Demo Household' },
              csrfToken: 'tok',
              isDevelopment: false,
            }),
            { status: 200 },
          );
        }
        if (url.includes('/api/v1/shell/nav-status')) {
          return new Response(JSON.stringify({ tidyUpCount: 7 }), { status: 200 });
        }
        return new Response('{}', { status: 404 });
      }),
    );

    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={qc}>
        <MemoryRouter initialEntries={['/today']}>
          <AuthProvider>
            <Routes>
              <Route element={<AppShell />}>
                <Route path="/today" element={<div>Today content</div>} />
              </Route>
            </Routes>
          </AuthProvider>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    expect(await screen.findByTestId('tidyup-badge')).toHaveTextContent('7');
    expect(screen.getByText('Demo Household')).toBeInTheDocument();

    // Open mobile Quick-Add sheet and verify "Count stock" links to /pantry/take-stock (defect fix!)
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    const countStockLink = screen.getByRole('link', { name: /Count stock/i });
    expect(countStockLink).toHaveAttribute('href', '/pantry/take-stock');
  });
});
