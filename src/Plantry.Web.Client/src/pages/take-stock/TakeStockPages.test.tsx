import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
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
  it('forwards explicit defaultLocationId on inline product creation (Bug 2 fix)', async () => {
    vi.spyOn(takeStockApi, 'getWalk').mockResolvedValue(walkFixture);
    const addSpy = vi.spyOn(takeStockApi, 'addItem').mockResolvedValue({
      productId: '55555555-5555-5555-5555-555555555555',
      productName: 'Olive Oil',
      unitCode: 'L',
      unitId,
      countedValue: 1,
    });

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
  });
});
