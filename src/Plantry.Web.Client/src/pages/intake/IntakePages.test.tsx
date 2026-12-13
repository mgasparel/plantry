import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { intakeApi, type Review, type ReviewRow } from '../../api/slice6';
import { IntakeManualPage } from './IntakeManualPage';
import { IntakeReviewPage } from './IntakeReviewPage';
import { IntakeUploadPage } from './IntakeUploadPage';
import { draftFor, selectStaged, section } from './intakeReviewLogic';

const ref = {
  products: [
    {
      id: 'milk',
      name: 'Milk',
      defaults: { unitId: 'l', locationId: 'fridge', expiry: '2026-08-21' },
      skus: [],
    },
  ],
  units: [{ id: 'l', code: 'L', name: 'Litre' }],
  locations: [{ id: 'fridge', name: 'Fridge' }],
  stores: [],
  categories: [],
};
const row: ReviewRow = {
  line: {
    lineId: 'one',
    receiptText: 'MILK',
    status: 'Pending',
    confidence: 'High',
    productId: null,
    quantity: null,
    unitId: null,
    locationId: null,
    price: null,
    expiryDate: null,
    skuId: null,
    suggestedPrice: 3.99,
    isNewProduct: false,
    newProductName: null,
    newProductCategoryId: null,
    priceDeltaPercent: null,
    dealHit: false,
  },
  prefill: {
    productId: 'milk',
    productName: 'Milk',
    quantity: 1,
    unitId: 'l',
    locationId: 'fridge',
    expiry: '2026-08-21',
    price: 3.99,
    skuId: null,
  },
  alternatives: null,
};
const review: Review = {
  ...ref,
  sessionId: 'test',
  merchantText: 'Store',
  merchantTextRaw: 'Store',
  sessionDate: '2026-08-15',
  today: '2026-08-15',
  scanVia: 'photo',
  scannedLabel: 'Just now',
  selectedStoreId: null,
  storeBranch: null,
  purchaseDate: null,
  purchaseTime: null,
  purchaseDateRaw: null,
  purchaseTimeRaw: null,
  subtotal: null,
  tax: null,
  total: 3.99,
  trailingAverageBasket: null,
  payment: null,
  receiptNo: null,
  currencySymbol: '$',
  lines: [row],
  stagedProducts: null,
};

function display(element: React.ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={['/intake/review/test']}>
        <Routes>
          <Route path="/intake/review/:sessionId" element={element} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('Intake', () => {
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it('locks upload and offers manual entry when AI parsing is disabled', async () => {
    vi.spyOn(intakeApi, 'overview').mockResolvedValue({
      aiAvailable: false,
      currencySymbol: '$',
      recentIntakes: [],
      groceriesTotal: 0,
      receiptsScanned: 0,
      itemsInPantry: 0,
      expiringSoonCount: 0,
      averageReviewTimeDisplay: '—',
    });
    display(<IntakeUploadPage />);
    expect(await screen.findByText('Receipt scanning is unavailable')).toBeVisible();
    expect(screen.queryByLabelText('Receipt photo')).toBeNull();
    expect(screen.getByText('Enter your purchase manually')).toHaveAttribute(
      'href',
      '/intake/manual',
    );
  });

  it('keeps the typed store and server-prefilled manual line after a rejected purchase', async () => {
    vi.spyOn(intakeApi, 'options').mockResolvedValue({
      today: '2026-08-15',
      currencySymbol: '$',
      reference: ref,
    });
    const submit = vi.spyOn(intakeApi, 'log').mockRejectedValue(new Error('Choose another store'));
    display(<IntakeManualPage />);
    fireEvent.change(await screen.findByLabelText('Store'), { target: { value: 'Elm Street' } });
    fireEvent.click(screen.getByText('+ Add line'));
    fireEvent.click(screen.getByText('Milk'));
    expect(screen.getByLabelText('Expiry')).toHaveValue('2026-08-21');
    fireEvent.click(screen.getByText('Save line'));
    fireEvent.click(screen.getByText('Log purchase'));
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose another store');
    expect(submit.mock.calls[0]?.[0].lines?.[0]).toMatchObject({
      productId: 'milk',
      unitId: 'l',
      locationId: 'fridge',
      expiryDate: '2026-08-21',
    });
    expect(screen.getByText('Milk')).toBeVisible();
    expect(screen.getByRole('combobox')).toHaveValue('Elm Street');
  });

  it('demotes a sure match for editing and uses the single-line route with the changed quantity', async () => {
    vi.spyOn(intakeApi, 'review').mockResolvedValue(review);
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Choose another unit'));
    display(<IntakeReviewPage />);
    fireEvent.click(await screen.findByRole('checkbox'));
    expect(screen.queryByText('Confirm 1 match')).toBeNull();
    fireEvent.change(screen.getByLabelText('Quantity'), { target: { value: '3' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() =>
      expect(save).toHaveBeenCalledWith(
        'test',
        'one',
        expect.objectContaining({ quantity: '3', productId: 'milk' }),
      ),
    );
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose another unit');
    expect(screen.getByLabelText('Quantity')).toHaveValue(3);
    expect(screen.getByText('Finish receipt')).toBeDisabled();
  });

  it('keeps incomplete suggestions in the deck and reuses staged defaults across lines', () => {
    const incomplete = { ...row, prefill: { ...row.prefill, locationId: null } };
    const selected = selectStaged(draftFor(incomplete), {
      id: 'stage',
      name: 'Oats',
      categoryId: null,
      defaultUnitId: 'g',
      defaultLocationId: 'cupboard',
    });
    expect(selected).toMatchObject({
      createNew: true,
      productId: null,
      skuId: null,
      stagedProductId: 'stage',
      newProductName: 'Oats',
      newProductDefaultUnitId: 'g',
      newProductDefaultLocationId: 'cupboard',
      locationId: 'cupboard',
      unitId: 'g',
    });
    expect(section(incomplete, false)).toBe('needs');
  });
});
