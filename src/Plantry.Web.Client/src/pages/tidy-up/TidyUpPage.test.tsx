import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { TidyUpPage } from './TidyUpPage';
import { ToastProvider } from '../../components/ui/ToastContext';
import { tidyUpApi } from '../../api/slice2';

describe('TidyUpPage', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  it('renders open findings, links Catalog fixes inside SPA, and syncs nav badge on dismiss', async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const prodId = '11111111-1111-1111-1111-111111111111';

    vi.spyOn(tidyUpApi, 'get').mockResolvedValue({
      openCount: 1,
      isAllTidy: false,
      groups: [
        {
          detectorId: 'missing-default-location',
          title: 'Missing default location',
          consequence: 'Stocking requires picking a location manually.',
          iconName: 'map-pin',
          severity: 'Advisory',
          rows: [
            {
              detectorId: 'missing-default-location',
              subjectId: prodId,
              subjectName: 'Oat Milk',
              specifics: 'no default location',
              consequence: 'Won’t pre-fill location.',
              fixUrl: `/Catalog/Products/${prodId}`,
              fixLabel: 'Set location',
              factsFingerprint: 'fp-1',
            },
          ],
        },
      ],
      dismissed: [],
    });

    const dismissSpy = vi.spyOn(tidyUpApi, 'dismiss').mockResolvedValue({
      openCount: 0,
      isAllTidy: true,
      groups: [],
      dismissed: [
        {
          finding: {
            detectorId: 'missing-default-location',
            subjectId: prodId,
            subjectName: 'Oat Milk',
            specifics: 'no default location',
            consequence: 'Won’t pre-fill location.',
            fixUrl: `/Catalog/Products/${prodId}`,
            fixLabel: 'Set location',
            factsFingerprint: 'fp-1',
          },
          dismissedAtUtc: '2026-12-13T12:00:00Z',
          dismissedAgo: 'today',
        },
      ],
    });

    render(
      <QueryClientProvider client={queryClient}>
        <ToastProvider>
          <MemoryRouter>
            <TidyUpPage />
          </MemoryRouter>
        </ToastProvider>
      </QueryClientProvider>,
    );

    const fixLink = await screen.findByRole('link', { name: /Set location/i });
    expect(fixLink.getAttribute('href')).toBe(`/catalog/products/${prodId}`);

    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));

    await waitFor(() => {
      expect(dismissSpy).toHaveBeenCalledWith('missing-default-location', prodId, 'fp-1');
    });
    expect(await screen.findByRole('heading', { name: 'All tidy' })).toBeInTheDocument();
    expect(screen.getByText('Dismissed (1)')).toBeInTheDocument();
    expect(queryClient.getQueryData(['shell', 'nav-status'])).toEqual({ tidyUpCount: 0 });
  });
});
