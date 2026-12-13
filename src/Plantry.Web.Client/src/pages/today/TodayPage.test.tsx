import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { TodayPage } from './TodayPage';
import { todayApi } from '../../api/slice3';

describe('TodayPage', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  it('deep-links expiring soon rows to SPA pantry product detail and renders banners without email copy', async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const prodId = '22222222-2222-2222-2222-222222222222';

    vi.spyOn(todayApi, 'get').mockResolvedValue({
      greeting: 'Good morning, Rivera.',
      householdName: 'Rivera',
      dateDisplay: 'Thursday, June 18',
      today: '2026-06-18',
      expiringSoonDays: 10,
      isColdStart: false,
      showTakeStockCta: false,
      pendingReviewBanners: [
        {
          kind: 'intake',
          sessionId: 'sess-1',
          title: '3 items from Costco are ready to review',
          sub: 'Receipt · 2 hours ago',
          actionUrl: '/Intake/Review/sess-1',
          createdAt: '2026-06-18T10:00:00Z',
        },
      ],
      plannedMealsToday: [],
      allMealsPlanned: false,
      expiringSoon: [
        {
          productId: prodId,
          name: 'Spinach',
          totalQuantity: 200,
          displayUnitCode: 'g',
          locationDisplay: 'Fridge',
          soonestExpiry: '2026-06-19',
          daysLeft: 1,
          isExpired: false,
          expiryLabel: 'Tomorrow',
          expiryTier: 'urgent',
        },
      ],
      expiringUrgent: true,
      stats: {
        rotatingFactText: '0 items expired in the last 30 days.',
        streakChips: [{ icon: '🔥', value: '3-week', label: 'planning streak' }],
      },
    });

    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter>
          <TodayPage />
        </MemoryRouter>
      </QueryClientProvider>,
    );

    expect(await screen.findByText('Good morning, Rivera.')).toBeInTheDocument();
    expect(screen.getByText('Next 10 days')).toBeInTheDocument();
    expect(screen.getByText('Receipt · 2 hours ago')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Review' })).toHaveAttribute('href', '/intake/review/sess-1');
    const spinachLink = screen.getByRole('link', { name: /Spinach/i });
    expect(spinachLink.getAttribute('href')).toBe(`/pantry/products/${prodId}`);
  });
});
