import { apiFetch } from './client';
import type { components } from './schema';

export type TakeStockLocationsResponse = components['schemas']['TakeStockLocationsResponse'];
export type TakeStockLocationDto = components['schemas']['TakeStockLocationDto'];
export type TakeStockWalkResponse = components['schemas']['TakeStockWalkResponse'];
export type TakeStockWalkRowDto = components['schemas']['TakeStockWalkRowDto'];
export type TakeStockUnitMetaDto = components['schemas']['TakeStockUnitMetaDto'];
export type TakeStockProductSearchResponse = components['schemas']['TakeStockProductSearchResponse'];
export type TakeStockProductSearchHitDto = components['schemas']['TakeStockProductSearchHitDto'];
export type TakeStockLotsResponse = components['schemas']['TakeStockLotsResponse'];
export type TakeStockLotDto = components['schemas']['TakeStockLotDto'];
export type SaveTakeStockLotsResponse = components['schemas']['SaveTakeStockLotsResponse'];
export type SaveTakeStockCountsResponse = components['schemas']['SaveTakeStockCountsResponse'];
export type CompleteTakeStockResponse = components['schemas']['CompleteTakeStockResponse'];
export type AddTakeStockItemResponse = components['schemas']['AddTakeStockItemResponse'];
export type TakeStockNoLocationResponse = components['schemas']['TakeStockNoLocationResponse'];
export type SaveTakeStockNoLocationResponse = components['schemas']['SaveTakeStockNoLocationResponse'];

export const takeStockApi = {
  getLocations(): Promise<TakeStockLocationsResponse> {
    return apiFetch<TakeStockLocationsResponse>('/api/v1/take-stock/locations');
  },

  getWalk(locationId: string): Promise<TakeStockWalkResponse> {
    return apiFetch<TakeStockWalkResponse>(`/api/v1/take-stock/locations/${encodeURIComponent(locationId)}`);
  },

  searchProducts(q: string): Promise<TakeStockProductSearchResponse> {
    return apiFetch<TakeStockProductSearchResponse>(
      `/api/v1/take-stock/products/search?q=${encodeURIComponent(q)}`,
    );
  },

  listLots(locationId: string, productId: string): Promise<TakeStockLotsResponse> {
    return apiFetch<TakeStockLotsResponse>(
      `/api/v1/take-stock/locations/${encodeURIComponent(locationId)}/products/${encodeURIComponent(productId)}/lots`,
    );
  },

  saveLots(
    locationId: string,
    productId: string,
    adjustments: Array<{
      entryId: string | null;
      amount: number;
      unitId: string;
      reason: string | null;
      expiryDate: string | null;
      setExpiry: boolean;
    }>,
  ): Promise<SaveTakeStockLotsResponse> {
    return apiFetch<SaveTakeStockLotsResponse>(
      `/api/v1/take-stock/locations/${encodeURIComponent(locationId)}/products/${encodeURIComponent(productId)}/lots`,
      {
        method: 'PUT',
        body: JSON.stringify({ adjustments }),
      },
    );
  },

  saveCounts(
    locationId: string,
    items: Array<{
      productId: string;
      countedValue: number;
      countedUnitId: string | null;
      reason: string | null;
      expiryDate: string | null;
    }>,
  ): Promise<SaveTakeStockCountsResponse> {
    return apiFetch<SaveTakeStockCountsResponse>(
      `/api/v1/take-stock/locations/${encodeURIComponent(locationId)}/counts`,
      {
        method: 'POST',
        body: JSON.stringify({ items }),
      },
    );
  },

  completeLocation(locationId: string): Promise<CompleteTakeStockResponse> {
    return apiFetch<CompleteTakeStockResponse>(
      `/api/v1/take-stock/locations/${encodeURIComponent(locationId)}/complete`,
      { method: 'POST' },
    );
  },

  addItem(
    locationId: string,
    body: {
      name: string;
      defaultUnitId: string;
      countedValue: number;
      countedUnitId?: string | null;
      newGroupId?: string | null;
      newGroupName?: string | null;
      categoryId?: string | null;
      defaultLocationId?: string | null;
      expiryDate?: string | null;
      conversionFactor?: number | null;
    },
  ): Promise<AddTakeStockItemResponse> {
    return apiFetch<AddTakeStockItemResponse>(
      `/api/v1/take-stock/locations/${encodeURIComponent(locationId)}/items`,
      {
        method: 'POST',
        body: JSON.stringify({
          name: body.name,
          defaultUnitId: body.defaultUnitId,
          countedValue: body.countedValue,
          countedUnitId: body.countedUnitId ?? null,
          newGroupId: body.newGroupId ?? null,
          newGroupName: body.newGroupName ?? null,
          categoryId: body.categoryId ?? null,
          defaultLocationId: body.defaultLocationId ?? null,
          expiryDate: body.expiryDate ?? null,
          conversionFactor: body.conversionFactor ?? null,
        }),
      },
    );
  },

  addConversion(
    locationId: string,
    body: { productId: string; fromUnitId: string; toUnitId: string; factor: number },
  ): Promise<void> {
    return apiFetch<void>(
      `/api/v1/take-stock/locations/${encodeURIComponent(locationId)}/conversions`,
      {
        method: 'POST',
        body: JSON.stringify(body),
      },
    );
  },

  getNoLocation(): Promise<TakeStockNoLocationResponse> {
    return apiFetch<TakeStockNoLocationResponse>('/api/v1/take-stock/no-location');
  },

  saveNoLocation(
    items: Array<{
      productId: string;
      locationId: string;
      countedValue: number;
      countedUnitId: string;
    }>,
  ): Promise<SaveTakeStockNoLocationResponse> {
    return apiFetch<SaveTakeStockNoLocationResponse>('/api/v1/take-stock/no-location', {
      method: 'POST',
      body: JSON.stringify({ items }),
    });
  },
};
