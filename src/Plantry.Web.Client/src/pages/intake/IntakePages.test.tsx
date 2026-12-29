import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ApiError } from '../../api/client';
import { AUTH_SESSION_QUERY_KEY, AuthProvider } from '../../auth/AuthContext';
import { intakeApi, type Review, type ReviewRow } from '../../api/slice6';
import { complete } from './IntakeFields';
import { IntakeManualPage } from './IntakeManualPage';
import { IntakeSessionPage } from './IntakeHistory';
import { IntakeReviewPage } from './IntakeReviewPage';
import { IntakeUploadPage } from './IntakeUploadPage';
import { approvedSizeFor, draftFor, rebaseDraft, selectProduct, selectStaged, section } from './intakeReviewLogic';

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
  originalMerchantText: 'Store',
  effectiveStoreId: null,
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

function display(element: React.ReactNode, household = 'home', user = 'member') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(AUTH_SESSION_QUERY_KEY, {
    authenticated: true, household: { id: household, name: 'Home' },
    user: { id: user, displayName: 'Member', email: 'member@test.local' },
    csrfToken: 'test', isDevelopment: false,
  });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={['/intake/review/test']}>
        <AuthProvider>
          <Routes>
            <Route path="/intake/review/:sessionId" element={element} />
            <Route path="/intake/session/:sessionId" element={<p>Purchase saved</p>} />
          </Routes>
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return client;
}

describe('Intake', () => {
  afterEach(() => {
    cleanup();
    window.sessionStorage.clear();
    vi.useRealTimers();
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
    expect(await screen.findByText("Receipt scanning isn't set up")).toBeVisible();
    expect(screen.queryByLabelText('Receipt photo')).toBeNull();
    expect(screen.getByText('No receipt? Enter it manually')).toHaveAttribute(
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
    const submit = vi.spyOn(intakeApi, 'log').mockRejectedValue(new ApiError(422, { errorCode: 'unknown_store', detail: 'Choose another store' }));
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
    fireEvent.change(screen.getByRole('combobox'), { target: { value: 'Market' } });
    fireEvent.click(screen.getByText('Log purchase'));
    await waitFor(() => expect(submit).toHaveBeenCalledTimes(2));
    expect(submit.mock.calls[1]![0]).toEqual({ ...submit.mock.calls[0]![0], merchantText: 'Market' });
  });

  const packDestinations = {
    saleUnits: 2, packsPerSaleUnit: 1, quantityPerPack: 12,
    portions: [
      { unitId: 'l', locationId: 'fridge', quantity: 12, expiryDate: '2026-08-21' },
      { unitId: 'l', locationId: 'garage', quantity: 12, expiryDate: '2026-08-24' },
    ],
  };
  const splitLocations = [...ref.locations, { id: 'garage', name: 'Garage' }];

  it('keeps saved manual pack facts through rematching, editing and reloading a retry', async () => {
    const options = {
      ...ref,
      locations: splitLocations,
      units: [...ref.units, { id: 'ea', code: 'ea', name: 'Each' }],
      products: [...ref.products, { id: 'cream', name: 'Cream',
        defaults: { unitId: 'ea', locationId: 'garage', expiry: '2026-09-01' }, skus: [] }],
    };
    vi.spyOn(intakeApi, 'options').mockResolvedValue({ today: '2026-08-15', currencySymbol: '$', reference: options });
    const submit = vi.spyOn(intakeApi, 'log').mockRejectedValue(new Error('Connection lost'));
    display(<IntakeManualPage />);
    fireEvent.click(await screen.findByText('+ Add line'));
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Set pack sizes'));
    fireEvent.change(screen.getByLabelText('Purchased units'), { target: { value: '2' } });
    fireEvent.change(screen.getByLabelText('Quantity per pack'), { target: { value: '12' } });
    fireEvent.click(screen.getByText('Choose locations by pack'));
    fireEvent.change(screen.getByLabelText('Pack 2 location'), { target: { value: 'garage' } });
    fireEvent.change(screen.getByLabelText('Pack 2 expiry'), { target: { value: '2026-08-24' } });
    fireEvent.click(screen.getByText('Save line'));
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Change match'));
    fireEvent.click(screen.getByText('Cream'));
    expect(screen.getByLabelText('Unit')).toHaveValue('l');
    expect(screen.getByLabelText('Quantity')).toHaveValue(24);
    expect(screen.getByLabelText('Pack 2 location')).toHaveValue('garage');
    expect(screen.getByLabelText('Pack 2 expiry')).toHaveValue('2026-08-24');
    fireEvent.click(screen.getByText('Save line'));
    fireEvent.click(screen.getByText('Log purchase'));
    await screen.findByText('Connection lost');
    const request = submit.mock.calls[0]![0];
    expect(request.lines?.[0]).toMatchObject({
      productId: 'cream', quantity: 24, unitId: 'l', locationId: 'fridge', expiryDate: '2026-08-21',
      breakdown: packDestinations,
    });
    cleanup();
    display(<IntakeManualPage />);
    expect(await screen.findByText('12 L · Fridge · Expires 2026-08-21')).toBeVisible();
    expect(screen.getByText('12 L · Garage · Expires 2026-08-24')).toBeVisible();
    fireEvent.click(screen.getByText('Retry purchase'));
    await waitFor(() => expect(submit).toHaveBeenCalledTimes(2));
    expect(submit.mock.calls[1]![0]).toEqual(request);
  });

  it.each([true, false])('corrects a new product and reloads the reviewed packs (staged: %s)', async staged => {
    const alias = { id: 'stage-one', name: 'Mlik', categoryId: null, defaultUnitId: 'l', defaultLocationId: 'fridge' };
    const saved: ReviewRow = {
      ...row,
      line: { ...row.line, status: 'Confirmed', isNewProduct: true, newProductName: 'Mlik',
        newProductDefaultUnitId: 'l', newProductDefaultLocationId: 'fridge',
        stagedProductId: staged ? alias.id : null, quantity: 24, unitId: 'l', locationId: 'fridge', price: 12 },
      prefill: { ...row.prefill, productId: null, productName: null, quantity: 24, price: 12 },
      observedCases: 2, approvedPerCase: 12, breakdown: staged ? packDestinations : null,
    };
    const original = { ...review, reviewToken: 'first', locations: splitLocations, lines: [saved],
      stagedProducts: staged ? [alias, { ...alias, id: 'other-stage', name: 'Cream' }] : [] };
    const fetch = vi.spyOn(intakeApi, 'review').mockResolvedValue(original);
    const save = vi.spyOn(intakeApi, 'save').mockImplementation(async (_session, _line, edit) => {
      const corrected = { ...alias, id: 'stage-two', name: edit.newProductName! };
      fetch.mockResolvedValue({ ...original, reviewToken: 'second', stagedProducts: [...original.stagedProducts, corrected], lines: [{
        ...saved, line: { ...saved.line, newProductName: corrected.name, stagedProductId: corrected.id },
        approvedPerCase: edit.format?.unitsPerCase, breakdown: edit.breakdown,
        prefill: { ...saved.prefill, quantity: edit.quantity ?? null },
      }] });
      return {} as Awaited<ReturnType<typeof intakeApi.save>>;
    });
    display(<IntakeReviewPage />);
    fireEvent.click(await screen.findByText('Edit'));
    if (staged) {
      fireEvent.click(screen.getByText('Change match'));
      fireEvent.click(screen.getByRole('button', { name: 'Cream New in this review' }));
      expect(screen.getByLabelText(/Units per case/)).toHaveValue(null);
      expect(screen.getByText('Save changes')).toBeDisabled();
      expect(screen.getByLabelText('Pack 2 expiry')).toHaveValue('2026-08-24');
      fireEvent.click(screen.getByText('Change match'));
      fireEvent.click(screen.getByText('New product'));
    } else {
      fireEvent.click(screen.getByText('Choose locations by pack'));
      fireEvent.change(screen.getByLabelText('Pack 2 location'), { target: { value: 'garage' } });
      fireEvent.change(screen.getByLabelText('Pack 2 expiry'), { target: { value: '2026-08-24' } });
    }
    fireEvent.change(screen.getByLabelText('Product name'), { target: { value: 'Milk' } });
    expect(screen.getByLabelText('Quantity')).toHaveValue(24);
    expect(screen.getByLabelText('Pack 2 expiry')).toHaveValue('2026-08-24');
    fireEvent.click(screen.getByText('Save changes'));
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]![2]).toMatchObject({
      createNew: true, stagedProductId: null, newProductName: 'Milk', newProductDefaultLocationId: 'fridge',
      unitId: 'l', quantity: 24, price: 12, format: { unitsPerCase: 12 }, breakdown: packDestinations,
    });
    await waitFor(() => expect(fetch).toHaveBeenCalledTimes(2));
    expect(await screen.findByText('12 L · Fridge · Expires 2026-08-21')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: /12 L · Garage/ }));
    expect(screen.getByRole('dialog')).toHaveTextContent('Milk');
    expect(screen.getByText('New in this review')).toBeVisible();
    expect(screen.getByLabelText('Quantity')).toHaveValue(24);
    expect(screen.getByLabelText(/Units per case/)).toHaveValue(12);
    expect(screen.getByLabelText('Pack 1 location')).toHaveValue('fridge');
    expect(screen.getByLabelText('Pack 1 expiry')).toHaveValue('2026-08-21');
    expect(screen.getByLabelText('Pack 2 location')).toHaveValue('garage');
    expect(screen.getByLabelText('Pack 2 expiry')).toHaveValue('2026-08-24');
  });

  it('requires applying a history-free rematch unit to every pack after acknowledging the change', async () => {
    const cartons = { id: 'cartons', name: 'Cartons', defaults: { ...ref.products[0]!.defaults, unitId: 'ea' }, skus: [] };
    const saved: ReviewRow = {
      ...row, itemSource: 'ApprovedPair', observedCases: 2, approvedPerCase: 12,
      line: { ...row.line, status: 'Confirmed', productId: cartons.id, quantity: 24, unitId: 'ea', price: 12 },
      prefill: { ...row.prefill, productId: cartons.id, productName: cartons.name, unitId: 'ea', quantity: 24, price: 12 },
      pack: { productId: cartons.id, unitId: 'ea', unitsPerCase: 12, ambiguous: false, requiresChoice: false, cleared: false },
      breakdown: { ...packDestinations, portions: packDestinations.portions.map(p => ({ ...p, unitId: 'ea' })) },
    };
    const original = {
      ...review, reviewToken: 'first', units: [...ref.units, { id: 'ea', code: 'ea', name: 'Each' }],
      products: [...ref.products, cartons], locations: splitLocations, lines: [saved],
    };
    vi.spyOn(intakeApi, 'review').mockResolvedValueOnce(original).mockResolvedValue({
      ...original, reviewToken: 'second', lines: [{
        ...saved, line: { ...saved.line, productId: 'milk', unitId: 'l' }, pack: null,
        prefill: { ...saved.prefill, productId: 'milk', productName: 'Milk', unitId: 'l' }, breakdown: packDestinations,
      }],
    });
    const preview = vi.spyOn(intakeApi, 'countPreview').mockImplementation(async (_session, _line, _product, size) => ({
      quantity: size == null ? null : 2 * size, unitId: 'l', estimate: null, pack: null,
    }));
    const save = vi.spyOn(intakeApi, 'save').mockResolvedValue({} as Awaited<ReturnType<typeof intakeApi.save>>);
    display(<IntakeReviewPage />);
    fireEvent.click(await screen.findByText('Edit'));
    fireEvent.click(screen.getByText('Change match'));
    fireEvent.click(screen.getByText('Milk'));
    await waitFor(() => expect(preview).toHaveBeenCalledWith('test', 'one', 'milk', undefined, 'first'));
    fireEvent.change(screen.getByLabelText(/Units per case/), { target: { value: '12' } });
    await waitFor(() => expect(preview).toHaveBeenLastCalledWith('test', 'one', 'milk', 12, 'first'));
    expect(await screen.findByText(/New unit: L/)).toBeVisible();
    fireEvent.click(screen.getByRole('checkbox', { name: /checked my edits/ }));
    expect(screen.getByLabelText('Unit')).toHaveValue('ea');
    expect(screen.getByText('Save changes')).toBeDisabled();
    expect(save).not.toHaveBeenCalled();
    fireEvent.click(screen.getByText('Apply pack changes'));
    expect(screen.getByLabelText('Unit')).toHaveValue('l');
    expect(screen.getByLabelText('Quantity')).toHaveValue(24);
    expect(screen.getByText('Save changes')).toBeEnabled();
    fireEvent.click(screen.getByText('Save changes'));
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]![2]).toMatchObject({
      productId: 'milk', unitId: 'l', quantity: 24, price: 12, format: { unitsPerCase: 12 },
      breakdown: packDestinations,
    });
    expect(await screen.findByText('12 L · Fridge · Expires 2026-08-21')).toBeVisible();
    expect(screen.getByText('12 L · Garage · Expires 2026-08-24')).toBeVisible();
  });

  it('keeps saved portions for explicit review when a replacement receipt match has a different case size', async () => {
    const pack = { productId: 'milk', unitId: 'l', unitsPerCase: 12, ambiguous: false,
      requiresChoice: false, cleared: false };
    const saved: ReviewRow = {
      ...row, line: { ...row.line, status: 'Confirmed', productId: 'milk', quantity: 24 },
      itemSource: 'ApprovedPair', observedCases: 2, approvedPerCase: 12, pack,
      prefill: { ...row.prefill, quantity: 24 }, breakdown: packDestinations,
    };
    const replacement = { ...ref.products[0]!, id: 'cream', name: 'Cream' };
    vi.spyOn(intakeApi, 'review').mockResolvedValue({
      ...review, locations: splitLocations, products: [...ref.products, replacement], lines: [saved],
    });
    vi.spyOn(intakeApi, 'countPreview').mockResolvedValue({
      quantity: 16, unitId: 'l', estimate: null, pack: { ...pack, productId: 'cream', unitsPerCase: 8 },
    });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Review stopped'));
    display(<IntakeReviewPage />);
    fireEvent.click(await screen.findByRole('button', { name: /12 L · Garage/ }));
    fireEvent.click(screen.getByText('Wrong product — review again'));
    fireEvent.click(screen.getByText('Cream'));
    const apply = await screen.findByText('Apply pack changes');
    expect(screen.getByText('Save changes')).toBeDisabled();
    expect(screen.getByLabelText('Quantity')).toHaveValue(24);
    expect(screen.getByLabelText('Pack 2 expiry')).toHaveValue('2026-08-24');
    fireEvent.click(apply);
    expect(screen.getByLabelText('Quantity')).toHaveValue(16);
    fireEvent.click(screen.getByRole('checkbox', { name: /checked my edits/ }));
    fireEvent.click(screen.getByText('Save changes'));
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]![2]).toMatchObject({
      productId: 'cream', quantity: 16, unitId: 'l',
      breakdown: { ...packDestinations, quantityPerPack: 8,
        portions: packDestinations.portions.map(portion => ({ ...portion, quantity: 8 })) },
    });
  });

  it('retains the original split during a suggestion refresh and blocks incompatible portion units', () => {
    const original = { ...row, prefill: { ...row.prefill, quantity: 24 }, breakdown: packDestinations };
    const fresh = { ...row, prefill: { ...row.prefill, productId: 'cream', unitId: 'ea', quantity: 2 } };
    expect(section(original, false)).toBe('needs');
    const refreshed = rebaseDraft(original, fresh, draftFor(original));
    expect(refreshed).toMatchObject({ quantity: 24, unitId: 'l', breakdown: packDestinations, needsReview: true });
    expect(complete({ ...refreshed, needsReview: false, unitId: 'ea' })).toBe(false);
    const staged = selectStaged(refreshed, {
      id: 'stage', name: 'Cream', categoryId: null, defaultUnitId: 'ea', defaultLocationId: 'garage',
    });
    expect(staged).toMatchObject({ quantity: 24, unitId: 'l', locationId: 'fridge', breakdown: packDestinations });
  });

  it('keeps the two saved pack destinations and dates when regrouping a manual line', async () => {
    const options = { ...ref, locations: [...ref.locations, { id: 'garage', name: 'Garage' }] };
    vi.spyOn(intakeApi, 'options').mockResolvedValue({ today: '2026-08-15', currencySymbol: '$', reference: options });
    const submit = vi.spyOn(intakeApi, 'log').mockRejectedValue(new Error('Connection lost'));
    display(<IntakeManualPage />);
    fireEvent.click(await screen.findByText('+ Add line'));
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Set pack sizes'));
    fireEvent.change(screen.getByLabelText('Purchased units'), { target: { value: '2' } });
    fireEvent.change(screen.getByLabelText('Quantity per pack'), { target: { value: '12' } });
    fireEvent.click(screen.getByText('Choose locations by pack'));
    fireEvent.change(screen.getByLabelText('Pack 2 location'), { target: { value: 'garage' } });
    fireEvent.change(screen.getByLabelText('Pack 2 expiry'), { target: { value: '2026-08-24' } });
    fireEvent.click(screen.getByText('Save line'));
    fireEvent.click(screen.getByText('Milk'));

    const quantity = screen.getByLabelText('Quantity');
    expect(quantity).toHaveAttribute('readonly');
    expect(screen.getByLabelText('Increase quantity')).toBeDisabled();
    expect(screen.getByLabelText('Decrease quantity')).toBeDisabled();
    fireEvent.change(quantity, { target: { value: '25' } });
    fireEvent.change(quantity, { target: { value: '24' } });
    fireEvent.change(screen.getByLabelText('Purchased units'), { target: { value: '1' } });
    expect(screen.getByText('Save line')).toBeDisabled();
    expect(screen.getByRole('alert')).toHaveTextContent('Review the pack changes');
    fireEvent.change(screen.getByLabelText('Packs per unit'), { target: { value: '2' } });
    expect(screen.getByText('Save line')).toBeEnabled();
    expect(quantity).toHaveValue(24);
    expect(screen.getByLabelText('Pack 2 expiry')).toHaveValue('2026-08-24');
    fireEvent.click(screen.getByText('Save line'));
    fireEvent.click(screen.getByText('Log purchase'));
    await screen.findByText('Connection lost');
    expect(submit.mock.calls[0]![0].lines?.[0]).toMatchObject({
      quantity: 24, breakdown: { saleUnits: 1, packsPerSaleUnit: 2, quantityPerPack: 12,
        portions: [
          { locationId: 'fridge', quantity: 12, expiryDate: '2026-08-21' },
          { locationId: 'garage', quantity: 12, expiryDate: '2026-08-24' },
        ] },
    });
  });

  it('retries the exact manual purchase across midnight and starts a new purchase with a fresh UUIDv7', async () => {
    const options = { ...ref, locations: [...ref.locations, { id: 'garage', name: 'Garage' }] };
    vi.spyOn(intakeApi, 'options').mockResolvedValue({ today: '2026-08-15', currencySymbol: '$', reference: options });
    const submit = vi.spyOn(intakeApi, 'log').mockRejectedValue(new Error('Connection lost'));
    const before = Date.parse('2026-08-15T23:59:59.123Z');
    vi.setSystemTime(before);
    display(<IntakeManualPage />);
    fireEvent.click(await screen.findByText('+ Add line'));
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Set pack sizes'));
    fireEvent.change(screen.getByLabelText('Purchased units'), { target: { value: '2' } });
    fireEvent.change(screen.getByLabelText('Quantity per pack'), { target: { value: '12' } });
    fireEvent.click(screen.getByText('Choose locations by pack'));
    fireEvent.change(screen.getByLabelText('Pack 2 location'), { target: { value: 'garage' } });
    expect(screen.queryByLabelText('Location')).toBeNull();
    expect(screen.queryByLabelText('Expiry')).toBeNull();
    fireEvent.change(screen.getByLabelText('Pack 2 expiry'), { target: { value: '2026-08-24' } });
    fireEvent.change(screen.getByLabelText('Price'), { target: { value: '12' } });
    fireEvent.click(screen.getByText('Save line'));
    expect(screen.getByText('12 L · Fridge · Expires 2026-08-21')).toBeVisible();
    expect(screen.getByText('12 L · Garage · Expires 2026-08-24')).toBeVisible();
    fireEvent.click(screen.getByText('Milk'));
    expect(screen.getByLabelText('Pack 2 expiry')).toHaveValue('2026-08-24');
    fireEvent.click(screen.getByText('Save line'));
    fireEvent.click(screen.getByText('Log purchase'));
    await screen.findByText('Connection lost');
    const first = submit.mock.calls[0]![0];
    expect(first.sessionId).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    const time = parseInt(first.sessionId.replaceAll('-', '').slice(0, 12), 16);
    expect(time).toBe(before);
    expect(first.purchaseDate).toBe('2026-08-15');
    expect(first.lines?.[0]).toMatchObject({ price: '12',
      quantity: 24, breakdown: { saleUnits: 2, packsPerSaleUnit: 1, quantityPerPack: 12,
        portions: [
          { locationId: 'fridge', quantity: 12, expiryDate: '2026-08-21' },
          { locationId: 'garage', quantity: 12, expiryDate: '2026-08-24' },
        ] },
    });
    vi.setSystemTime(Date.parse('2026-08-16T00:00:01.123Z'));
    vi.mocked(intakeApi.options).mockResolvedValue({ today: '2026-08-16', currencySymbol: '$', reference: options });
    for (const [household, user] of [['another-home', 'member'], ['home', 'other-member']]) {
      cleanup();
      display(<IntakeManualPage />, household, user);
      expect(await screen.findByText('Log purchase')).toBeDisabled();
      expect(screen.queryByText('Milk')).toBeNull();
      expect(screen.getByLabelText('Purchase date')).toHaveValue('2026-08-16');
    }
    cleanup();
    display(<IntakeManualPage />);
    expect(await screen.findByText('Retry purchase')).toBeEnabled();
    expect(screen.getByText('12 L · Garage · Expires 2026-08-24')).toBeVisible();
    expect(screen.getByLabelText('Purchase date')).toHaveValue('2026-08-15');
    expect(screen.getByLabelText('Purchase date')).toBeDisabled();
    expect(screen.getByText('+ Add line')).toBeDisabled();
    submit.mockRejectedValueOnce(new ApiError(422, {
      errorCode: 'invalid_breakdown', sessionStatus: 'Ready', detail: 'Location unavailable',
    }));
    fireEvent.click(screen.getByText('Retry purchase'));
    await screen.findByText('Location unavailable');
    expect(submit.mock.calls[1]![0]).toEqual(first);
    expect(screen.getByLabelText('Purchase date')).toBeDisabled();
    submit.mockResolvedValueOnce({ sessionId: first.sessionId });
    fireEvent.click(screen.getByText('Retry purchase'));
    await screen.findByText('Purchase saved');
    expect(submit.mock.calls[2]![0]).toEqual(first);

    cleanup();
    display(<IntakeManualPage />);
    fireEvent.click(await screen.findByText('+ Add line'));
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Save line'));
    fireEvent.click(screen.getByText('Log purchase'));
    await waitFor(() => expect(submit).toHaveBeenCalledTimes(4));
    expect(submit.mock.calls[3]![0].sessionId).not.toBe(first.sessionId);
  });

  it('clears a pending submission only when a new purchase is deliberately started', async () => {
    vi.spyOn(intakeApi, 'options').mockResolvedValue({ today: '2026-08-15', currencySymbol: '$', reference: ref });
    const submit = vi.spyOn(intakeApi, 'log').mockRejectedValue(new Error('Connection lost'));
    display(<IntakeManualPage />);
    fireEvent.click(await screen.findByText('+ Add line'));
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Save line'));
    fireEvent.click(screen.getByText('Log purchase'));
    await screen.findByText('Connection lost');
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true);
    fireEvent.click(screen.getByText('Start new purchase'));
    expect(screen.getByText('Retry purchase')).toBeEnabled();
    fireEvent.click(screen.getByText('Start new purchase'));
    expect(confirm).toHaveBeenCalledTimes(2);
    expect(await screen.findByText('Log purchase')).toBeDisabled();
    cleanup();
    display(<IntakeManualPage />);
    expect(await screen.findByText('Log purchase')).toBeDisabled();
    fireEvent.click(screen.getByText('+ Add line'));
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Save line'));
    fireEvent.click(screen.getByText('Log purchase'));
    await waitFor(() => expect(submit).toHaveBeenCalledTimes(2));
    expect(submit.mock.calls[1]![0].sessionId).not.toBe(submit.mock.calls[0]![0].sessionId);
  });

  it('reloads and edits per-pack destinations and dates without displaying unused line defaults', async () => {
    const locations = [...ref.locations, { id: 'garage', name: 'Garage' }];
    const saved = {
      ...row,
      line: { ...row.line, status: 'Confirmed', quantity: 24, locationId: 'archived', expiryDate: '2026-08-21' },
      prefill: { ...row.prefill, quantity: 24, locationId: 'archived' },
      observedCases: 2,
      approvedPerCase: 12,
      breakdown: {
        saleUnits: 2, packsPerSaleUnit: 1, quantityPerPack: 12,
        portions: [
          { quantity: 12, unitId: 'l', locationId: 'fridge', expiryDate: '2026-08-22' },
          { quantity: 12, unitId: 'l', locationId: 'garage', expiryDate: '2026-08-24' },
        ],
      },
    };
    vi.spyOn(intakeApi, 'review').mockResolvedValue({ ...review, locations, lines: [saved] });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Review stopped'));
    display(<IntakeReviewPage />);
    expect(await screen.findAllByText('12 L · Fridge · Expires 2026-08-22')).toHaveLength(1);
    expect(screen.getAllByText('12 L · Garage · Expires 2026-08-24')).toHaveLength(1);
    expect(screen.queryByText(/Expires 2026-08-21/)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: /12 L · Garage/ }));
    expect(screen.queryByLabelText('Location')).toBeNull();
    expect(screen.queryByLabelText('Expiry')).toBeNull();
    expect(screen.getByLabelText('Pack 1 location')).toHaveValue('fridge');
    expect(screen.getByLabelText('Pack 2 location')).toHaveValue('garage');
    expect(screen.getByLabelText('Pack 1 expiry')).toHaveValue('2026-08-22');
    expect(screen.getByLabelText('Pack 2 expiry')).toHaveValue('2026-08-24');
    fireEvent.change(screen.getByLabelText(/Units per case/), { target: { value: '8' } });
    expect(screen.getByText('Save changes')).toBeDisabled();
    expect(screen.getByLabelText('Pack 2 location')).toHaveValue('garage');
    fireEvent.click(screen.getByText('Apply pack changes'));
    expect(screen.getByText('Save changes')).toBeEnabled();
    expect(screen.getByLabelText('Quantity')).toHaveValue(16);
    fireEvent.change(screen.getByLabelText(/Units per case/), { target: { value: '12' } });
    fireEvent.click(screen.getByText('Apply pack changes'));
    fireEvent.change(screen.getByLabelText('Pack 1 expiry'), { target: { value: '2026-08-23' } });
    fireEvent.change(screen.getByLabelText('Pack 2 location'), { target: { value: 'fridge' } });
    fireEvent.click(screen.getByText('Save changes'));
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]![2].breakdown?.portions).toEqual([
      { quantity: 12, unitId: 'l', locationId: 'fridge', expiryDate: '2026-08-23' },
      { quantity: 12, unitId: 'l', locationId: 'fridge', expiryDate: '2026-08-24' },
    ]);
    fireEvent.click(screen.getByText('Use one location'));
    expect(screen.getByLabelText('Expiry')).toHaveValue('2026-08-21');
    fireEvent.change(screen.getByLabelText('Location'), { target: { value: 'garage' } });
    fireEvent.click(screen.getByText('Save changes'));
    await waitFor(() => expect(save).toHaveBeenCalledTimes(2));
    expect(save.mock.calls[1]![2]).toMatchObject({ locationId: 'garage', expiryDate: '2026-08-21',
      breakdown: { saleUnits: 2, packsPerSaleUnit: 1, quantityPerPack: 12, portions: null } });
  });

  it('shows individual expiry dates for measured portions and restores shared fields when cleared', async () => {
    vi.spyOn(intakeApi, 'options').mockResolvedValue({ today: '2026-08-15', currencySymbol: '$', reference: ref });
    display(<IntakeManualPage />);
    fireEvent.click(await screen.findByText('+ Add line'));
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Split into known portions'));
    expect(screen.queryByLabelText('Location')).toBeNull();
    expect(screen.queryByLabelText('Expiry')).toBeNull();
    fireEvent.change(screen.getByLabelText('Portion 1'), { target: { value: '0.4' } });
    fireEvent.change(screen.getByLabelText('Portion 2'), { target: { value: '0.6' } });
    fireEvent.change(screen.getByLabelText('Portion 1 expiry'), { target: { value: '2026-08-20' } });
    fireEvent.click(screen.getByText('Save line'));
    expect(screen.getByText('0.4 L · Fridge · Expires 2026-08-20')).toBeVisible();
    expect(screen.getByText('0.6 L · Fridge · Expires 2026-08-21')).toBeVisible();
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Clear breakdown'));
    expect(screen.getByLabelText('Location')).toHaveValue('fridge');
    expect(screen.getByLabelText('Expiry')).toHaveValue('2026-08-21');
  });

  it('rejects an infeasible manual expansion before creating pack editor rows', async () => {
    vi.spyOn(intakeApi, 'options').mockResolvedValue({ today: '2026-08-15', currencySymbol: '$', reference: ref });
    display(<IntakeManualPage />);
    fireEvent.click(await screen.findByText('+ Add line'));
    fireEvent.click(screen.getByText('Milk'));
    fireEvent.click(screen.getByText('Set pack sizes'));
    fireEvent.change(screen.getByLabelText('Purchased units'), { target: { value: '2147483647' } });
    expect(screen.getByRole('alert')).toHaveTextContent('Split this purchase');
    expect(screen.queryByText('Choose locations by pack')).toBeNull();
    expect(screen.getByText('Save line')).toBeDisabled();
  });

  it('does not report a quantity edit when confirming a prefilled line individually', async () => {
    vi.spyOn(intakeApi, 'review').mockResolvedValue(review);
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
    display(<IntakeReviewPage />);
    fireEvent.click(await screen.findByRole('checkbox'));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(save).toHaveBeenCalled());
    expect(save.mock.calls[0]![2].quantityEntered).not.toBe(true);
  });

  it.each([false, true])('requires approval of new wording and resolves a size conflict without editing quantity: %s',
    async (conflict) => {
      const pack = { productId: 'milk', unitId: 'l', unitsPerCase: 12, ambiguous: false, requiresChoice: conflict, cleared: false };
      const packed: ReviewRow = {
        ...row, itemSource: 'Identifier', itemIdentifier: '0017', observedCases: 2,
        printedPerCase: conflict ? 8 : null, pack, requiresIndividualReview: true,
        prefill: { ...row.prefill, quantity: conflict ? null : 24, locationId: null },
      };
      vi.spyOn(intakeApi, 'review').mockResolvedValue({ ...review, reviewToken: 'first', lines: [packed] });
      const preview = vi.spyOn(intakeApi, 'countPreview').mockResolvedValue({
        quantity: 16, unitId: 'l', estimate: null, pack,
      });
      const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
      display(<IntakeReviewPage />);
      const approval = await screen.findByRole('checkbox', { name: /Confirm new wording/ });
      fireEvent.change(screen.getByLabelText('Location'), { target: { value: 'fridge' } });
      if (conflict) {
        expect(screen.getByRole('alert')).toHaveTextContent('12 per case. This receipt says 8');
        expect(screen.getByLabelText('Quantity')).toHaveValue(null);
        fireEvent.click(screen.getByRole('button', { name: 'Use 8 from receipt' }));
        await screen.findByText('2 × 8 = 16 L');
        expect(preview).toHaveBeenCalledWith('test', 'one', 'milk', 8, 'first');
      } else {
        expect(screen.getByText(/2 × 12 = 24 L/)).toBeVisible();
        expect(screen.getByLabelText(/Units per case/)).toHaveValue(12);
      }
      const confirm = screen.getByRole('button', { name: 'Confirm' });
      fireEvent.click(confirm);
      expect(save).not.toHaveBeenCalled();
      fireEvent.click(approval);
      fireEvent.click(confirm);
      await waitFor(() => expect(save).toHaveBeenCalled());
      const edit = save.mock.calls[0]![2];
      expect(edit).toMatchObject({ quantity: conflict ? 16 : 24, approveStoreItem: true, reviewToken: 'first' });
      expect(edit.quantityEntered).not.toBe(true);
      if (conflict) expect(edit.format).toEqual({ unitsPerCase: 8 });
      else expect(edit).not.toHaveProperty('format');
    },
  );

  it('refreshes untouched defaults and preserves explicit edits and clears across header saves', () => {
    const next: ReviewRow = { ...row, prefill: { ...row.prefill,
      productId: 'different', quantity: 7, locationId: 'pantry', expiry: '2026-08-23' } };
    const draft = { ...draftFor(row), price: '5', expiryDate: null };
    expect(rebaseDraft(row, next, draft)).toMatchObject({
      productId: 'different', quantity: 7, price: '5', expiryDate: null, locationId: 'pantry',
      needsReview: false,
    });
    expect(rebaseDraft(row, next, { ...draft, quantity: '4', quantityEntered: true })).toMatchObject({
      quantity: 7, priorEdits: ['Quantity 4'], needsReview: true,
    });
  });

  it('saves a cleared pack as a draft and retains the missing quantity after reload', async () => {
    const pack = { productId: 'milk', unitId: 'l', unitsPerCase: 12, ambiguous: false,
      requiresChoice: false, cleared: false };
    const packed: ReviewRow = {
      ...row, itemSource: 'ApprovedPair', observedCases: 2, pack,
      prefill: { ...row.prefill, quantity: 24, locationId: null },
    };
    const clearedPack = { ...pack, cleared: true, requiresChoice: true };
    const reload = { ...packed, pack: clearedPack, prefill: { ...packed.prefill, quantity: null } };
    const fetch = vi.spyOn(intakeApi, 'review').mockResolvedValueOnce({ ...review, reviewToken: 'first', lines: [packed] })
      .mockResolvedValue({ ...review, reviewToken: 'second', lines: [reload] });
    const preview = vi.spyOn(intakeApi, 'countPreview').mockResolvedValue({
      quantity: null, unitId: 'l', estimate: null, pack: clearedPack,
    });
    const save = vi.spyOn(intakeApi, 'save').mockResolvedValue({} as Awaited<ReturnType<typeof intakeApi.save>>);
    display(<IntakeReviewPage />);
    const input = await screen.findByLabelText(/Units per case/);
    expect(screen.getByLabelText('Unit')).toBeDisabled();
    fireEvent.change(input, { target: { value: '' } });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Save draft' })).toBeEnabled());
    expect(preview).toHaveBeenCalledWith('test', 'one', 'milk', null, 'first');
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(fetch).toHaveBeenCalledTimes(2));
    expect(save.mock.calls[0]![2]).toMatchObject({ quantity: null, format: { unitsPerCase: null } });
    expect(screen.getByLabelText(/Units per case/)).toHaveValue(null);
    expect(screen.getByLabelText('Quantity')).toHaveValue(null);
    fireEvent.change(screen.getByLabelText('Price'), { target: { value: '4' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(save).toHaveBeenCalledTimes(2));
    expect(save.mock.calls[1]![2]).toMatchObject({ price: '4', quantity: null, reviewToken: 'second' });
    expect(save.mock.calls[1]![2]).not.toHaveProperty('format');
  });

  it('preserves edited staged details independently of the matched product', () => {
    const staged: ReviewRow = { ...row, line: { ...row.line, status: 'Confirmed', isNewProduct: true,
      newProductName: 'Original', newProductDefaultUnitId: 'l' },
      prefill: { ...row.prefill, productId: null, productName: null } };
    const draft = { ...draftFor(staged), newProductName: 'Corrected', newProductCategoryId: 'pantry',
      newProductDefaultLocationId: 'fridge', expiryDate: null };
    expect(rebaseDraft(staged, staged, draft, true)).toMatchObject({
      newProductName: 'Corrected', newProductCategoryId: 'pantry', newProductDefaultLocationId: 'fridge',
      expiryDate: null, needsReview: false,
    });
  });

  it('ignores a delayed pack preview after a Store change and keeps skipped edits for review', async () => {
    const pack = { productId: 'milk', unitId: 'l', unitsPerCase: 12, ambiguous: false,
      requiresChoice: false, cleared: false };
    const first: ReviewRow = { ...row, itemSource: 'ApprovedPair', observedCases: 2, pack,
      requiresIndividualReview: true, prefill: { ...row.prefill, quantity: 24 } };
    const second = { ...row, requiresIndividualReview: true, line: { ...row.line, lineId: 'two', receiptText: 'NEXT' } };
    const changed: ReviewRow = { ...first, itemSource: 'Identifier', pack: { ...pack, productId: 'new', unitsPerCase: 6 },
      prefill: { ...first.prefill, productId: 'new', productName: 'New milk', quantity: 12 } };
    const newProduct = { ...ref.products[0]!, id: 'new', name: 'New milk' };
    vi.spyOn(intakeApi, 'review').mockResolvedValueOnce({ ...review, reviewToken: 'first', lines: [first, second] })
      .mockResolvedValue({ ...review, reviewToken: 'second', effectiveStoreId: 'new-store',
        products: [...ref.products, newProduct], lines: [changed, second] });
    vi.spyOn(intakeApi, 'header').mockResolvedValue({} as Awaited<ReturnType<typeof intakeApi.header>>);
    let finish!: (result: Awaited<ReturnType<typeof intakeApi.countPreview>>) => void;
    const preview = vi.spyOn(intakeApi, 'countPreview').mockImplementation(() =>
      new Promise((resolve) => { finish = resolve; }));
    display(<IntakeReviewPage />);
    fireEvent.change(await screen.findByLabelText(/Units per case/), { target: { value: '10' } });
    fireEvent.change(screen.getByLabelText('Price'), { target: { value: '5' } });
    await waitFor(() => expect(preview).toHaveBeenCalled());
    fireEvent.click(screen.getByRole('button', { name: 'Skip' }));
    fireEvent.click(screen.getByRole('button', { name: 'Edit receipt' }));
    fireEvent.change(screen.getByPlaceholderText('Choose or enter a store'), { target: { value: 'Other' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save header' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    fireEvent.click(screen.getByRole('button', { name: 'Undo skip' }));
    await screen.findByText(/Previous edits · 10 units per case/);
    await act(async () => finish({ quantity: 20, unitId: 'l', estimate: null, pack }));
    expect(screen.getByLabelText('Price')).toHaveValue(5);
    expect(screen.getByLabelText('Quantity')).toHaveValue(12);
    expect(screen.getByLabelText(/Units per case/)).toHaveValue(6);
    expect(screen.getByRole('button', { name: 'Confirm' })).toBeDisabled();
  });

  it.each(['size', 'measured'])('reissues a pending %s preview after a date-only header edit', async (kind) => {
    const pack = { productId: 'milk', unitId: 'l', unitsPerCase: 12, ambiguous: false,
      requiresChoice: false, cleared: false };
    const first: ReviewRow = { ...row, itemSource: 'ApprovedPair', requiresIndividualReview: true,
      ...(kind === 'size' ? { observedCases: 2, pack } : { measured: true }),
      prefill: { ...row.prefill, quantity: 24 } };
    const otherProduct = { ...ref.products[0]!, id: 'second', name: 'Second milk' };
    const second = { ...row, requiresIndividualReview: true, line: { ...row.line, lineId: 'two', receiptText: 'NEXT' } };
    const original = { ...review, reviewToken: 'first', products: [...ref.products, otherProduct],
      lines: [first, second] };
    vi.spyOn(intakeApi, 'review').mockResolvedValueOnce(original)
      .mockResolvedValue({ ...original, reviewToken: 'second', purchaseDateRaw: '2026-08-16' });
    vi.spyOn(intakeApi, 'header').mockResolvedValue({} as Awaited<ReturnType<typeof intakeApi.header>>);
    let finish!: (result: Awaited<ReturnType<typeof intakeApi.countPreview>>) => void;
    const preview = vi.spyOn(intakeApi, 'countPreview')
      .mockImplementationOnce(() => new Promise((resolve) => { finish = resolve; }))
      .mockResolvedValue({ quantity: 20, unitId: 'l', estimate: null,
        pack: kind === 'size' ? pack : null, basisToken: kind === 'measured' ? 'fresh' : null });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
    display(<IntakeReviewPage />);
    if (kind === 'size') {
      fireEvent.change(await screen.findByLabelText(/Units per case/), { target: { value: '10' } });
    } else {
      fireEvent.click(await screen.findByText('Change match'));
      fireEvent.click(screen.getByRole('button', { name: 'Second milk' }));
    }
    fireEvent.change(screen.getByLabelText('Price'), { target: { value: '5' } });
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(1));
    fireEvent.click(screen.getByRole('button', { name: 'Skip' }));
    fireEvent.click(screen.getByRole('button', { name: 'Edit receipt' }));
    fireEvent.change(screen.getByLabelText('Purchase date'), { target: { value: '2026-08-16' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save header' }));
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(2));
    expect(preview.mock.calls[1]).toEqual(['test', 'one', kind === 'size' ? 'milk' : 'second',
      kind === 'size' ? 10 : undefined, 'second']);
    fireEvent.click(screen.getByRole('button', { name: 'Undo skip' }));
    await waitFor(() => expect(screen.getByLabelText('Quantity')).toHaveValue(20));
    await act(async () => finish({ quantity: 99, unitId: 'l', estimate: null, basisToken: 'stale' }));
    expect(screen.getByLabelText('Quantity')).toHaveValue(20);
    expect(screen.getByLabelText('Price')).toHaveValue(5);
    const confirm = screen.getByRole('button', { name: 'Confirm' });
    expect(confirm).toBeEnabled();
    fireEvent.click(confirm);
    await waitFor(() => expect(save).toHaveBeenCalled());
    expect(save.mock.calls[0]![2]).toMatchObject({ reviewToken: 'second', quantity: 20, price: '5',
      ...(kind === 'size' ? { format: { unitsPerCase: 10 } } : { basisToken: 'fresh' }) });
  });

  it.each([false, true])('keeps the new product defaults or explicit clears on a header reload: %s',
    async (clear) => {
      const nextProduct = { ...ref.products[0]!, id: 'second', name: 'Second milk',
        defaults: { unitId: 'l', locationId: 'pantry', expiry: '2026-09-10' } };
      const initial = { ...review, reviewToken: 'first', products: [...ref.products, nextProduct],
        locations: [...ref.locations, { id: 'pantry', name: 'Pantry' }],
        lines: [{ ...row, requiresIndividualReview: true }] };
      vi.spyOn(intakeApi, 'review').mockResolvedValueOnce(initial).mockResolvedValue({
        ...initial, reviewToken: 'second', purchaseDateRaw: '2026-08-16',
      });
      vi.spyOn(intakeApi, 'header').mockResolvedValue({} as Awaited<ReturnType<typeof intakeApi.header>>);
      display(<IntakeReviewPage />);
      if (clear) {
        fireEvent.change(await screen.findByLabelText('Expiry'), { target: { value: '' } });
        fireEvent.change(screen.getByLabelText('Location'), { target: { value: '' } });
      }
      fireEvent.click(await screen.findByText('Change match'));
      fireEvent.click(screen.getByRole('button', { name: 'Second milk' }));
      fireEvent.change(screen.getByLabelText('Price'), { target: { value: '5' } });
      expect(screen.getByLabelText('Location')).toHaveValue(clear ? '' : 'pantry');
      expect(screen.getByLabelText('Expiry')).toHaveValue(clear ? '' : '2026-09-10');
      fireEvent.click(screen.getByRole('button', { name: 'Edit receipt' }));
      fireEvent.change(screen.getByLabelText('Purchase date'), { target: { value: '2026-08-16' } });
      fireEvent.click(screen.getByRole('button', { name: 'Save header' }));
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
      expect(screen.getByLabelText('Location')).toHaveValue(clear ? '' : 'pantry');
      expect(screen.getByLabelText('Expiry')).toHaveValue(clear ? '' : '2026-09-10');
      expect(screen.getByLabelText('Price')).toHaveValue(5);
    },
  );

  it('keeps a skipped price edit out of bulk confirmation after a Store change', async () => {
    const first: ReviewRow = {
      ...row, itemSource: 'Unfamiliar', requiresIndividualReview: true,
      line: { ...row.line, suggestedPrice: 12 }, prefill: { ...row.prefill, price: 12 },
    };
    const second: ReviewRow = {
      ...first, line: { ...first.line, lineId: 'two', receiptText: 'CLEAN', suggestedPrice: 7 },
      prefill: { ...first.prefill, price: 7 },
    };
    const approved = (line: ReviewRow): ReviewRow => ({
      ...line, itemSource: 'ApprovedPair', requiresIndividualReview: false,
    });
    const switched = {
      ...review, merchantText: 'Other', effectiveStoreId: 'other', reviewToken: 'second',
      lines: [approved(first), approved(second)],
    };
    vi.spyOn(intakeApi, 'review')
      .mockResolvedValueOnce({ ...review, reviewToken: 'first', lines: [first, second] })
      .mockResolvedValueOnce(switched)
      .mockResolvedValue({
        ...switched, reviewToken: 'third',
        lines: [approved(first), { ...approved(second),
          line: { ...second.line, status: 'Confirmed', productId: 'milk' } }],
      });
    vi.spyOn(intakeApi, 'header').mockResolvedValue({} as Awaited<ReturnType<typeof intakeApi.header>>);
    const bulk = vi.spyOn(intakeApi, 'bulk').mockResolvedValue({
      confirmedLineIds: ['two'], lines: [], status: 'Confirmed',
    });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
    display(<IntakeReviewPage />);
    fireEvent.change(await screen.findByLabelText('Price'), { target: { value: '5' } });
    fireEvent.click(screen.getByRole('button', { name: 'Skip' }));
    fireEvent.click(screen.getByRole('button', { name: 'Edit receipt' }));
    fireEvent.change(screen.getByPlaceholderText('Choose or enter a store'), { target: { value: 'Other' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save header' }));
    const confirm = await screen.findByRole('button', { name: 'Confirm 1 match' });
    expect(screen.getByLabelText('Price')).toHaveValue(5);
    expect(screen.getByRole('button', { name: /MILK/ })).toHaveTextContent('$5.00');
    fireEvent.click(confirm);
    await waitFor(() => expect(bulk).toHaveBeenCalledWith('test', ['two'], 'second'));
    await screen.findByText('Edit');
    expect(screen.getByLabelText('Price')).toHaveValue(5);
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(save).toHaveBeenCalled());
    expect(save.mock.calls[0]![2]).toMatchObject({ price: '5', reviewToken: 'third' });
  });

  it.each([6, null])('scopes the old approved size to its product when rematching to %s', async (size) => {
    const packed: ReviewRow = {
      ...row, observedCases: 2, approvedPerCase: 12, itemSource: 'ApprovedPair',
      line: { ...row.line, status: 'Confirmed', productId: 'milk', unitId: 'ea', quantity: 24 },
      prefill: { ...row.prefill, quantity: 24, unitId: 'ea' },
      pack: { productId: 'milk', unitId: 'ea', unitsPerCase: 12, ambiguous: false,
        requiresChoice: false, cleared: false },
    };
    const nextProduct = { ...ref.products[0]!, id: 'cherry', name: 'Cherry',
      defaults: { ...ref.products[0]!.defaults, unitId: 'ea' } };
    vi.spyOn(intakeApi, 'review').mockResolvedValue({
      ...review, reviewToken: 'first', lines: [packed], products: [...ref.products, nextProduct],
      units: [...ref.units, { id: 'ea', code: 'ea', name: 'Each' }],
    });
    const pack = { productId: 'cherry', unitId: 'ea', unitsPerCase: size, ambiguous: false,
      requiresChoice: size === null, cleared: false };
    const preview = vi.spyOn(intakeApi, 'countPreview').mockResolvedValueOnce({
      quantity: size == null ? null : 12, unitId: 'ea', estimate: null, pack,
    }).mockResolvedValue({ quantity: 12, unitId: 'ea', estimate: null, pack });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
    display(<IntakeReviewPage />);
    fireEvent.click(await screen.findByText('Edit'));
    expect(screen.getByLabelText(/Units per case/)).toHaveValue(12);
    fireEvent.click(screen.getByText('Change match'));
    fireEvent.click(screen.getByRole('button', { name: 'Cherry' }));
    await waitFor(() => expect(preview).toHaveBeenCalledWith('test', 'one', 'cherry', undefined, 'first'));
    await waitFor(() => expect(screen.getByLabelText(/Units per case/)).toHaveValue(size));
    if (size == null) {
      expect(screen.getByLabelText('Quantity')).toHaveValue(null);
      expect(screen.getByRole('button', { name: 'Save changes' })).toBeDisabled();
      fireEvent.change(screen.getByLabelText(/Units per case/), { target: { value: '6' } });
      await screen.findByText('2 × 6 = 12 ea');
    } else {
      expect(await screen.findByText(/2 × 6 = 12 ea/)).toHaveTextContent('From your purchases');
    }
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(save).toHaveBeenCalled());
    const edit = save.mock.calls[0]![2];
    expect(edit).toMatchObject({ productId: 'cherry', quantity: 12, unitId: 'ea', reviewToken: 'first' });
    if (size === null) expect(edit.format).toEqual({ unitsPerCase: 6 });
    else expect(edit).not.toHaveProperty('format');
  });

  it('does not reuse a saved format after changing SKU or unit', () => {
    const packed = { ...row, approvedPerCase: 12, prefill: { ...row.prefill, skuId: 'original' } };
    const draft = draftFor(packed);
    expect(approvedSizeFor(packed, draft)).toBe(12);
    expect(approvedSizeFor(packed, { ...draft, unitId: 'ea' })).toBeNull();
    expect(approvedSizeFor(packed, { ...draft, skuId: 'other' })).toBeNull();
  });

  it('previews and saves two volume cases with separate destinations without pack history', async () => {
    const packed: ReviewRow = {
      ...row, itemSource: 'Unfamiliar', observedCases: 2, pack: null, requiresIndividualReview: true,
      prefill: { ...row.prefill, quantity: 2, price: 12 },
    };
    const original = { ...review, reviewToken: 'first', locations: splitLocations, lines: [packed] };
    vi.spyOn(intakeApi, 'review').mockResolvedValueOnce(original).mockResolvedValue({
      ...original, reviewToken: 'second', lines: [{
        ...packed, line: { ...packed.line, status: 'Confirmed', productId: 'milk', quantity: 24 },
        prefill: { ...packed.prefill, quantity: 24 }, approvedPerCase: 12, breakdown: packDestinations,
      }],
    });
    const preview = vi.spyOn(intakeApi, 'countPreview').mockImplementation(async (_session, _line, _product, size) => ({
      quantity: size == null ? null : 2 * size, unitId: 'l', estimate: null, pack: null,
    }));
    const save = vi.spyOn(intakeApi, 'save').mockResolvedValue({} as Awaited<ReturnType<typeof intakeApi.save>>);
    display(<IntakeReviewPage />);
    const size = await screen.findByLabelText(/Units per case/);
    const confirm = screen.getByRole('button', { name: 'Confirm' });
    expect(confirm).toBeDisabled();
    fireEvent.change(size, { target: { value: '12' } });
    await waitFor(() => expect(confirm).toBeEnabled());
    fireEvent.change(size, { target: { value: '' } });
    await waitFor(() => expect(preview).toHaveBeenLastCalledWith('test', 'one', 'milk', null, 'first'));
    expect(confirm).toBeDisabled();
    expect(screen.getByLabelText('Quantity')).toHaveValue(null);
    fireEvent.change(size, { target: { value: '12' } });
    await waitFor(() => expect(confirm).toBeEnabled());
    expect(preview).toHaveBeenLastCalledWith('test', 'one', 'milk', 12, 'first');
    expect(screen.getByLabelText('Quantity')).toHaveValue(24);
    expect(screen.getByLabelText('Quantity')).toHaveAttribute('readonly');
    expect(screen.getByLabelText('Unit')).toHaveValue('l');
    fireEvent.click(screen.getByText('Choose locations by pack'));
    fireEvent.change(screen.getByLabelText('Pack 2 location'), { target: { value: 'garage' } });
    fireEvent.change(screen.getByLabelText('Pack 2 expiry'), { target: { value: '2026-08-24' } });
    fireEvent.click(confirm);
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]![2]).toMatchObject({
      productId: 'milk', quantity: 24, unitId: 'l', format: { unitsPerCase: 12 },
      breakdown: packDestinations, reviewToken: 'first',
    });
    expect(await screen.findByText('12 L · Fridge · Expires 2026-08-21')).toBeVisible();
    expect(screen.getByText('12 L · Garage · Expires 2026-08-24')).toBeVisible();
  });

  it('keeps printed contents separate from the household format and stocking quantity', async () => {
    const packed: ReviewRow = {
      ...row,
      itemIdentifier: '0017',
      observedCases: 2,
      printedPerCase: 8,
      prefill: { ...row.prefill, quantity: 24 },
    };
    vi.spyOn(intakeApi, 'review').mockResolvedValue({ ...review, lines: [packed] });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
    display(<IntakeReviewPage />);
    fireEvent.click(await screen.findByRole('checkbox'));
    expect(screen.getByText('Item 0017')).toBeVisible();
    expect(screen.getByText('Purchased cases 2')).toBeVisible();
    expect(screen.getByText('Printed units per case 8')).toBeVisible();
    const field = screen.getByLabelText(/Units per case/);
    expect(field).toHaveValue(null);
    fireEvent.change(field, { target: { value: '12' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(save).toHaveBeenCalled());
    expect(save.mock.calls[0]![2]).toMatchObject({ quantity: 24, format: { unitsPerCase: 12 } });
  });

  it.each([false, true])('saves the displayed format after a unit round trip: %s', async (changeUnit) => {
    const packed: ReviewRow = {
      ...row,
      line: { ...row.line, status: 'Confirmed', productId: 'milk' },
      approvedPerCase: 12,
      observedCases: 2,
    };
    const units = [...ref.units, { id: 'ea', code: 'ea', name: 'Each' }];
    vi.spyOn(intakeApi, 'review').mockResolvedValue({ ...review, units, lines: [packed] });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
    display(<IntakeReviewPage />);
    fireEvent.click(await screen.findByText('Edit'));
    const field = screen.getByLabelText(/Units per case/);
    expect(field).toHaveValue(12);
    if (changeUnit) {
      const unit = screen.getByLabelText('Unit');
      fireEvent.change(unit, { target: { value: 'ea' } });
      fireEvent.change(unit, { target: { value: 'l' } });
      expect(field).toHaveValue(null);
    }
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await waitFor(() => expect(save).toHaveBeenCalled());
    const edit = save.mock.calls[0]![2];
    expect(edit.unitId).toBe('l');
    if (changeUnit) expect(edit.format).toEqual({ unitsPerCase: null });
    else expect(edit).not.toHaveProperty('format');
  });

  it('shows why a count was suggested and keeps a price-only edit separate', async () => {
    const measured: ReviewRow = {
      ...row,
      measured: true,
      prefill: { ...row.prefill, quantity: 8 },
      estimate: { weight: 1.5, weightUnit: 'kg', eachCount: 8, confidence: 'High', source: 'PurchaseHistory', purchases: 3 },
    };
    vi.spyOn(intakeApi, 'review').mockResolvedValue({ ...review, lines: [measured] });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
    display(<IntakeReviewPage />);
    expect(await screen.findByText('Based on 3 purchases')).toBeVisible();
    fireEvent.click(screen.getByRole('checkbox'));
    fireEvent.change(screen.getByLabelText('Price'), { target: { value: '4' } });
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(save).toHaveBeenCalled());
    expect(save.mock.calls[0]![2]).toMatchObject({ quantity: 8, price: '4' });
    expect(save.mock.calls[0]![2].quantityEntered).not.toBe(true);
  });

  it.each([
    { code: 'pk', unitId: 'packs', source: 'PurchaseHistory' },
    { code: 'dozen', unitId: 'dozens', source: 'ConfirmedConversion' },
    { code: 'ea', unitId: 'pieces', source: 'Ai' },
    { code: 'pk', unitId: undefined, source: undefined },
  ])('shows the original $code estimate unit after a draft unit change', async ({ code, unitId, source }) => {
    const stockUnit = unitId ?? 'packs';
    vi.spyOn(intakeApi, 'review').mockResolvedValue({
      ...review,
      products: [{
        id: 'fruit', name: 'Fruit', skus: [],
        defaults: { unitId: stockUnit, locationId: 'fridge', expiry: null },
      }],
      units: [
        { id: stockUnit, code, name: 'Stock unit' },
        { id: 'kg', code: 'kg', name: 'Kilogram' },
      ],
      lines: [{
        ...row,
        measured: true,
        requiresIndividualReview: true,
        prefill: { ...row.prefill, productId: 'fruit', productName: 'Fruit', quantity: 3, unitId: stockUnit },
        estimate: { weight: 1.5, weightUnit: 'kg', eachCount: 3, confidence: 'High', source, purchases: 2, unitId },
      }],
    });
    display(<IntakeReviewPage />);
    const hint = await screen.findByText(/1.5 kg ≈ 3/);
    expect(hint).toHaveTextContent('1.5 kg ≈ 3 ' + code);
    fireEvent.change(screen.getByLabelText('Unit'), { target: { value: 'kg' } });
    expect(hint).toHaveTextContent('1.5 kg ≈ 3 ' + code);
    expect(hint).not.toHaveTextContent('3 each');
  });

  it('marks the history quantity as estimated without adding a second unit', async () => {
    vi.spyOn(intakeApi, 'detail').mockResolvedValue({
      id: 'test', sourceType: 'Receipt', merchantText: 'Shop', resolvedPurchaseDate: '2026-08-15',
      scannedAtLocal: '2026-08-15T12:00:00Z', commitRecencyText: 'committed same day', scannedByName: 'Sam',
      displayCurrency: 'USD', currencySymbol: '$', itemsAdded: 1, stockedValue: 4,
      subtotal: null, tax: null, total: 4, receiptNumber: null, paymentDescriptor: null,
      lines: [{
        importLineId: 'one', lineNo: 1, receiptText: 'Fruit', productLabel: 'Fruit', productId: 'fruit',
        productLinkKind: 'pantry', isNewProduct: false, hasEachEstimate: true,
        quantityDisplay: '3 pk', priceDisplay: '$4.00', isDismissed: false, associationFlagged: false,
      }],
    });
    display(<IntakeSessionPage />);
    expect(await screen.findByText('Estimated')).toBeVisible();
    expect(screen.getByText('Estimated').closest('td')).toHaveTextContent('3 pk');
    expect(screen.queryByText(/≈ each/)).toBeNull();
  });

  it('requires individual review of an AI fallback and refreshes the estimate on rematch', async () => {
    vi.spyOn(intakeApi, 'review').mockResolvedValue({
      ...review,
      products: [...ref.products, { ...ref.products[0]!, name: 'Pears', id: 'pears' }],
      lines: [{ ...row, measured: true, requiresIndividualReview: true,
        estimate: { weight: 1.5, weightUnit: 'kg', eachCount: 1, confidence: 'High', source: 'Ai' } }],
    });
    vi.spyOn(intakeApi, 'countPreview').mockResolvedValue({
      quantity: 7, unitId: 'l', basisToken: 'preview-basis',
      estimate: { weight: 1.5, weightUnit: 'kg', eachCount: 7, confidence: 'Low', source: 'PurchaseHistory', purchases: 2 },
    });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
    display(<IntakeReviewPage />);
    expect(await screen.findByText(/AI estimate/)).toBeVisible();
    expect(screen.queryByRole('checkbox')).toBeNull();
    fireEvent.click(screen.getByText('Change match'));
    fireEvent.click(screen.getByRole('button', { name: 'Pears' }));
    expect(await screen.findByText(/Based on 2 purchases/)).toBeVisible();
    expect(screen.getByLabelText('Quantity')).toHaveValue(7);
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(save).toHaveBeenCalledWith('test', 'one',
      expect.objectContaining({ quantity: 7, basisToken: 'preview-basis' })));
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
        expect.objectContaining({ quantity: '3', quantityEntered: true, productId: 'milk' }),
      ),
    );
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose another unit');
    expect(screen.getByLabelText('Quantity')).toHaveValue(3);
    expect(screen.getByText('Finish receipt')).toBeDisabled();
  });

  it.each([
    { name: 'requires a new count', entered: 8, preview: null, expected: null, deliberate: false },
    { name: 'uses a new estimate', entered: 8, preview: 6, expected: 6, deliberate: false },
    { name: 'keeps a real edit', entered: 7, preview: 6, expected: 7, deliberate: true },
    { name: 'keeps a saved count', entered: 8, preview: null, expected: 8, deliberate: true, saved: true },
  ])('after a measured rematch, $name', async ({ entered, preview, expected, deliberate, saved }) => {
    const defaults = { unitId: 'ea', locationId: 'fridge', expiry: null };
    const estimate = { weight: 1.5, weightUnit: 'kg', eachCount: 8, confidence: 'High', source: 'PurchaseHistory', purchases: 3 };
    vi.spyOn(intakeApi, 'review').mockResolvedValue({
      ...review,
      units: [{ id: 'ea', name: 'Each', code: 'ea' }],
      products: [
        { name: 'Bananas', id: 'bananas', defaults, skus: [] },
        { name: 'Pears', id: 'pears', defaults, skus: [] },
      ],
      lines: [{
        ...row,
        measured: true,
        quantityEntered: saved,
        line: { ...row.line, receiptText: 'Fruit', confidence: 'Low' },
        prefill: { ...row.prefill, productId: 'bananas', productName: 'Bananas', unitId: 'ea', quantity: 8 },
        estimate: saved ? null : estimate,
      }],
    });
    vi.spyOn(intakeApi, 'countPreview').mockResolvedValue({
      quantity: preview, unitId: 'ea', basisToken: 'new-basis',
      estimate: preview === null ? null : { ...estimate, eachCount: preview },
    });
    const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
    display(<IntakeReviewPage />);
    const quantity = await screen.findByLabelText('Quantity');
    fireEvent.change(quantity, { target: { value: '7' } });
    if (entered === 8) fireEvent.change(quantity, { target: { value: '8.0' } });
    fireEvent.click(screen.getByText('Change match'));
    fireEvent.click(screen.getByRole('button', { name: 'Pears' }));
    const confirm = screen.getByRole('button', { name: 'Confirm' });
    if (expected === null) {
      await waitFor(() => expect(screen.getByLabelText('Unit')).toHaveValue('ea'));
      expect(quantity).toHaveValue(null);
      expect(confirm).toBeDisabled();
      fireEvent.change(quantity, { target: { value: '8' } });
      expect(confirm).toBeEnabled();
    } else {
      await waitFor(() => expect(confirm).toBeEnabled());
      expect(quantity).toHaveValue(expected);
      if (!deliberate) {
        // The new estimate becomes the baseline for further unsaved changes.
        fireEvent.change(quantity, { target: { value: '7' } });
        fireEvent.change(quantity, { target: { value: String(expected) } });
      }
    }
    fireEvent.click(confirm);
    await waitFor(() => expect(save).toHaveBeenCalled());
    const edit = save.mock.calls[0]![2];
    expect(edit).toMatchObject({ productId: 'pears', basisToken: 'new-basis' });
    expect(Number(edit.quantity)).toBe(expected ?? 8);
    expect(Boolean(edit.quantityEntered)).toBe(expected === null || deliberate);
    expect(edit).not.toHaveProperty('quantityBaseline');
  });

  it.each(['catalog', 'staged'])(
    'preserves the receipt measurements on save after a %s match',
    async (choice) => {
      const product = {
        id: 'beans',
        name: 'Beans',
        categoryId: null,
        defaultUnitId: 'ea',
        defaultLocationId: 'cupboard',
      };
      vi.spyOn(intakeApi, 'review').mockResolvedValue({
        ...review,
        units: [...ref.units, { id: 'ea', code: 'ea', name: 'Each' }],
        locations: [...ref.locations, { id: 'cupboard', name: 'Cupboard' }],
        products: [
          ...ref.products,
          {
            id: product.id,
            name: product.name,
            defaults: { unitId: 'ea', locationId: 'cupboard', expiry: '2027-10-01' },
            skus: [],
          },
        ],
        stagedProducts: choice === 'staged' ? [{ ...product, id: 'staged-beans' }] : null,
      });
      const save = vi.spyOn(intakeApi, 'save').mockRejectedValue(new Error('Request rejected'));
      display(<IntakeReviewPage />);
      fireEvent.click(await screen.findByRole('checkbox'));
      fireEvent.click(screen.getByText('Change match'));
      const name = choice === 'staged' ? 'Beans New in this review' : 'Beans';
      fireEvent.click(screen.getByRole('button', { name }));
      if (choice === 'staged') fireEvent.change(screen.getByLabelText('Location'), { target: { value: 'fridge' } });
      fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
      await waitFor(() =>
        expect(save).toHaveBeenCalledWith(
          'test',
          'one',
          expect.objectContaining({
            productId: choice === 'staged' ? null : 'beans',
            stagedProductId: choice === 'staged' ? 'staged-beans' : null,
            unitId: 'l',
            locationId: choice === 'catalog' ? 'cupboard' : 'fridge',
            expiryDate: choice === 'catalog' ? '2027-10-01' : null,
          }),
        ),
      );
    },
  );

  it('uses catalog defaults only for missing line fields when switching matches', () => {
    const original = {
      ...draftFor(row),
      unitId: 'ml',
      locationId: 'freezer',
      expiryDate: '2026-10-01',
      edited: { locationId: true as const, expiryDate: true as const },
    };
    expect(selectProduct(draftFor(), ref.products[0])).toMatchObject({
      unitId: 'l',
      locationId: 'fridge',
      expiryDate: '2026-08-21',
    });
    const cleared = selectProduct(original);
    expect(selectProduct(cleared, ref.products[0])).toMatchObject({
      productId: 'milk',
      unitId: 'ml',
      locationId: 'freezer',
      expiryDate: '2026-10-01',
    });
    expect(selectProduct({ ...cleared, unitId: '' }, ref.products[0])).toMatchObject({
      unitId: 'l',
      locationId: 'freezer',
    });
  });

  it('keeps staged product defaults separate from both chosen and empty lot locations', () => {
    const incomplete = { ...row, prefill: { ...row.prefill, locationId: null } };
    const staged = {
      id: 'stage',
      name: 'Oats',
      categoryId: null,
      defaultUnitId: 'g',
      defaultLocationId: 'cupboard',
    };
    expect(selectStaged(draftFor(row), staged)).toMatchObject({
      unitId: 'l',
      locationId: 'fridge',
      newProductDefaultUnitId: 'g',
      newProductDefaultLocationId: 'cupboard',
    });
    const selected = selectStaged({ ...draftFor(incomplete), unitId: '' }, staged);
    expect(selected).toMatchObject({
      createNew: true,
      productId: null,
      skuId: null,
      stagedProductId: 'stage',
      newProductName: 'Oats',
      newProductDefaultUnitId: 'g',
      newProductDefaultLocationId: 'cupboard',
      locationId: '',
      unitId: 'g',
    });
    expect(section(incomplete, false)).toBe('needs');
  });
});
