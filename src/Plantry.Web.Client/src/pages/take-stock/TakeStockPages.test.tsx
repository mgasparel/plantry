import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ToastProvider } from '../../components/ui/ToastContext';
import { takeStockApi, type TakeStockWalkResponse } from '../../api/slice5';
import { TakeStockWalkPage } from './TakeStockWalkPage';

const locId = '11111111-1111-1111-1111-111111111111';
const altLocId = '22222222-2222-2222-2222-222222222222';
const unitId = '33333333-3333-3333-3333-333333333333';
const prodId = '44444444-4444-4444-4444-444444444444';

const walkFixture: TakeStockWalkResponse = {
  locationId: locId,
  locationName: 'Fridge',
  lastCountedAt: null,
  countedAgo: 'Never counted',
  rows: [
    {
      productId: prodId,
      productName: 'Milk',
      recorded: 2,
      unitCode: 'L',
      unitId,
      hasActiveStock: true,
      supportedUnits: [{ unitId, code: 'L' }],
      categoryName: 'Dairy',
      categorySortOrder: 1,
    },
  ],
  units: [{ id: unitId, code: 'L', name: 'Liter', dimension: 'Volume' }],
  groups: [],
  categories: [],
  locations: [
    { id: locId, name: 'Fridge' },
    { id: altLocId, name: 'Pantry' },
  ],
};

describe('TakeStockWalkPage', () => {
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  function renderWalk() {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={qc}>
        <ToastProvider>
          <MemoryRouter initialEntries={[`/pantry/take-stock/walk/${locId}`]}>
            <Routes>
              <Route path="/pantry/take-stock/walk/:locationId" element={<TakeStockWalkPage />} />
            </Routes>
          </MemoryRouter>
        </ToastProvider>
      </QueryClientProvider>,
    );
    return qc;
  }

  it('forwards the default location and treats an inline opening count as saved', async () => {
    vi.spyOn(takeStockApi, 'getWalk').mockResolvedValue(walkFixture);
    const addSpy = vi.spyOn(takeStockApi, 'addItem').mockResolvedValue({
      productId: '55555555-5555-5555-5555-555555555555',
      productName: 'Olive Oil',
      unitCode: 'L',
      unitId,
      countedValue: 1,
    });
    renderWalk();

    await screen.findByText('Milk');
    fireEvent.click(screen.getByRole('button', { name: '+ Add item' }));
    fireEvent.click(screen.getByRole('radio', { name: 'Create new product' }));
    fireEvent.change(screen.getByLabelText('Product name'), { target: { value: 'Olive Oil' } });
    fireEvent.change(screen.getByLabelText('Default location (optional)'), { target: { value: altLocId } });
    fireEvent.click(screen.getByRole('button', { name: 'Create & add' }));

    await waitFor(() => expect(addSpy).toHaveBeenCalledTimes(1));
    expect(addSpy.mock.calls[0]?.[1]).toMatchObject({
      name: 'Olive Oil',
      defaultLocationId: altLocId,
    });
    await screen.findByText('Olive Oil');
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  });

  it('keeps edits across refetch and reconciles lots alongside scalar counts', async () => {
    const milk = walkFixture.rows[0]!;
    const cream = { ...milk, productId: 'cream', productName: 'Cream' };
    const walk = { ...walkFixture, rows: [milk, cream] };
    const getWalk = vi.spyOn(takeStockApi, 'getWalk').mockResolvedValue(walk);
    vi.spyOn(takeStockApi, 'listLots').mockResolvedValue({
      locationId: locId,
      productId: prodId,
      lots: [{ entryId: 'lot', quantity: 2, unitId, unitCode: 'L', expiryDate: null, isOpen: false }],
    });
    vi.spyOn(takeStockApi, 'saveLots').mockResolvedValue({
      countedAgo: 'Counted today',
      results: [{ entryId: 'lot', isSuccess: true, error: null }],
    });
    const saveCounts = vi.spyOn(takeStockApi, 'saveCounts').mockResolvedValue({
      countedAgo: 'Counted today',
      results: [{
        productId: 'cream', isSuccess: true, error: null, needsConversion: false,
        fromUnitCode: null, fromUnitId: null, toUnitCode: null, toUnitId: null,
      }],
    });
    const qc = renderWalk();
    fireEvent.click(await screen.findByText('Milk'));
    fireEvent.click(screen.getByText('Adjust individual lots & expiries'));
    fireEvent.change(await screen.findByLabelText('Counted (L)'), { target: { value: '1' } });
    fireEvent.click(screen.getByText('Done'));
    fireEvent.click(screen.getByText('Cream'));
    fireEvent.click(screen.getByLabelText('Increase counted quantity'));
    fireEvent.click(screen.getByText('Done'));

    getWalk.mockResolvedValue({ ...walk, countedAgo: 'Counted yesterday' });
    await act(() => qc.refetchQueries({ queryKey: ['take-stock', 'walk'] }));
    expect(screen.getByText('Lot edits ready')).toBeTruthy();
    getWalk.mockResolvedValue({ ...walk, rows: [{ ...milk, recorded: 1 }, cream] });
    fireEvent.click(screen.getByText('Save'));
    await screen.findByText('1 L on record');
    await screen.findByText('3 L on record');
    expect(saveCounts.mock.calls[0]?.[1]).toEqual([expect.objectContaining({ productId: 'cream', countedValue: 3 })]);
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  });
});
