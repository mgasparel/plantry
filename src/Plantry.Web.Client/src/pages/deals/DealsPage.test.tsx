import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ToastProvider } from '../../components/ui/ToastContext';
import { dealsApi, type DealsBoardResponse } from '../../api/slice4';
import { DealsPage } from './DealsPage';

const dealId = '11111111-1111-1111-1111-111111111111';

const sampleBoard: DealsBoardResponse = {
  displayCurrency: 'CAD',
  isEmpty: false,
  pendingCount: 2,
  alerts: [],
  activeDeals: [
    {
      dealId,
      storeId: '22222222-2222-2222-2222-222222222222',
      storeName: 'Metro',
      productId: '33333333-3333-3333-3333-333333333333',
      productName: 'Strawberries',
      displayName: 'Strawberries',
      categoryName: 'Produce',
      categoryLabel: 'Produce',
      rawName: 'STRAWBERRIES 1 LB',
      brand: null,
      saleStory: 'Save $2',
      price: 2.99,
      formattedPrice: '$2.99',
      quantity: 1,
      validFrom: '2026-07-01',
      validTo: '2026-07-07',
      autoMatched: true,
    },
  ],
  groupedByStore: [
    {
      label: 'Metro',
      deals: [
        {
          dealId,
          storeId: '22222222-2222-2222-2222-222222222222',
          storeName: 'Metro',
          productId: '33333333-3333-3333-3333-333333333333',
          productName: 'Strawberries',
          displayName: 'Strawberries',
          categoryName: 'Produce',
          categoryLabel: 'Produce',
          rawName: 'STRAWBERRIES 1 LB',
          brand: null,
          saleStory: 'Save $2',
          price: 2.99,
          formattedPrice: '$2.99',
          quantity: 1,
          validFrom: '2026-07-01',
          validTo: '2026-07-07',
          autoMatched: true,
        },
      ],
    },
  ],
  groupedByCategory: [
    {
      label: 'Produce',
      deals: [
        {
          dealId,
          storeId: '22222222-2222-2222-2222-222222222222',
          storeName: 'Metro',
          productId: '33333333-3333-3333-3333-333333333333',
          productName: 'Strawberries',
          displayName: 'Strawberries',
          categoryName: 'Produce',
          categoryLabel: 'Produce',
          rawName: 'STRAWBERRIES 1 LB',
          brand: null,
          saleStory: 'Save $2',
          price: 2.99,
          formattedPrice: '$2.99',
          quantity: 1,
          validFrom: '2026-07-01',
          validTo: '2026-07-07',
          autoMatched: true,
        },
      ],
    },
  ],
};

describe('DealsPage', () => {
  it('renders strictly one unique DOM node per deal id across store/category view switches', async () => {
    vi.spyOn(dealsApi, 'getBoard').mockResolvedValue(sampleBoard);
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    const { container } = render(
      <QueryClientProvider client={qc}>
        <ToastProvider>
          <MemoryRouter initialEntries={['/deals']}>
            <DealsPage />
          </MemoryRouter>
        </ToastProvider>
      </QueryClientProvider>,
    );

    await screen.findByText('Strawberries');
    expect(container.querySelectorAll(`#deal-${dealId}`)).toHaveLength(1);
    expect(screen.getByText('Metro (1)')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('radio', { name: 'By category' }));
    expect(screen.getByText('Produce (1)')).toBeInTheDocument();
    expect(container.querySelectorAll(`#deal-${dealId}`)).toHaveLength(1);
  });
});
