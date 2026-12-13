import { apiFetch } from './client';
import type { components } from './schema';

export type TodayResponse = components['schemas']['TodayResponse'];
export type TodayReviewBannerDto = components['schemas']['TodayReviewBannerDto'];
export type TodayMealSlotDto = components['schemas']['TodayMealSlotDto'];
export type TodayExpiringItemDto = components['schemas']['TodayExpiringItemDto'];

export type PantryListResponse = components['schemas']['PantryListResponse'];
export type PantryListItemDto = components['schemas']['PantryListItemDto'];
export type PantryAddStockOptionsResponse = components['schemas']['PantryAddStockOptionsResponse'];
export type PantryProductDetailResponse = components['schemas']['PantryProductDetailResponse'];
export type PantryConsumeResponse = components['schemas']['PantryConsumeResponse'];
export type PantryLotActionResponse = components['schemas']['PantryLotActionResponse'];
export type PantryMovePreviewResponse = components['schemas']['PantryMovePreviewResponse'];
export type PantryAmendPreviewResponse = components['schemas']['PantryAmendPreviewResponse'];
export type PantryStockLotDto = components['schemas']['PantryStockLotDto'];

export const todayApi = {
  get(): Promise<TodayResponse> {
    return apiFetch<TodayResponse>('/api/v1/today');
  },
};

export const pantryApi = {
  list(params: {
    scope?: string;
    q?: string;
    expiry?: string;
    category?: string;
    location?: string;
    hideVariants?: boolean;
    produced?: boolean;
    sort?: string;
    desc?: boolean;
  }): Promise<PantryListResponse> {
    const sp = new URLSearchParams();
    if (params.scope) sp.set('scope', params.scope);
    if (params.q) sp.set('q', params.q);
    if (params.expiry) sp.set('expiry', params.expiry);
    if (params.category) sp.set('category', params.category);
    if (params.location) sp.set('location', params.location);
    if (params.hideVariants) sp.set('hideVariants', 'true');
    if (params.produced) sp.set('produced', 'true');
    if (params.sort) sp.set('sort', params.sort);
    if (params.desc) sp.set('desc', 'true');
    const qs = sp.toString();
    return apiFetch<PantryListResponse>(`/api/v1/pantry/products${qs ? `?${qs}` : ''}`);
  },

  getAddStockOptions(): Promise<PantryAddStockOptionsResponse> {
    return apiFetch<PantryAddStockOptionsResponse>('/api/v1/pantry/add-stock-options');
  },

  addStock(body: {
    productId: string;
    quantity: number;
    unitId: string;
    locationId: string;
    expiryDate: string | null;
  }): Promise<{ entryId: string }> {
    return apiFetch<{ entryId: string }>('/api/v1/pantry/stock', {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },

  getProductDetail(id: string): Promise<PantryProductDetailResponse> {
    return apiFetch<PantryProductDetailResponse>(`/api/v1/pantry/products/${encodeURIComponent(id)}`);
  },

  addProductStock(
    id: string,
    body: { quantity: number; unitId: string; locationId: string; expiryDate: string | null },
  ): Promise<PantryProductDetailResponse> {
    return apiFetch<PantryProductDetailResponse>(`/api/v1/pantry/products/${encodeURIComponent(id)}/stock`, {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },

  consume(
    id: string,
    body: { amount: number; unitId: string; reason: 'Consumed' | 'Discarded' | 'Correction'; targetEntryId?: string | null },
  ): Promise<PantryConsumeResponse> {
    return apiFetch<PantryConsumeResponse>(`/api/v1/pantry/products/${encodeURIComponent(id)}/consume`, {
      method: 'POST',
      body: JSON.stringify({ ...body, targetEntryId: body.targetEntryId ?? null }),
    });
  },

  discardLot(id: string, entryId: string): Promise<PantryConsumeResponse> {
    return apiFetch<PantryConsumeResponse>(
      `/api/v1/pantry/products/${encodeURIComponent(id)}/lots/${encodeURIComponent(entryId)}/discard`,
      { method: 'POST' },
    );
  },

  markLotOpened(id: string, entryId: string): Promise<PantryLotActionResponse> {
    return apiFetch<PantryLotActionResponse>(
      `/api/v1/pantry/products/${encodeURIComponent(id)}/lots/${encodeURIComponent(entryId)}/open`,
      { method: 'POST' },
    );
  },

  unmarkLotOpened(id: string, entryId: string): Promise<PantryLotActionResponse> {
    return apiFetch<PantryLotActionResponse>(
      `/api/v1/pantry/products/${encodeURIComponent(id)}/lots/${encodeURIComponent(entryId)}/open`,
      { method: 'DELETE' },
    );
  },

  getMovePreview(id: string, entryId: string): Promise<PantryMovePreviewResponse> {
    return apiFetch<PantryMovePreviewResponse>(
      `/api/v1/pantry/products/${encodeURIComponent(id)}/lots/${encodeURIComponent(entryId)}/move-preview`,
    );
  },

  moveLot(id: string, entryId: string, body: { locationId: string; quantity: number }): Promise<PantryProductDetailResponse> {
    return apiFetch<PantryProductDetailResponse>(
      `/api/v1/pantry/products/${encodeURIComponent(id)}/lots/${encodeURIComponent(entryId)}/move`,
      { method: 'POST', body: JSON.stringify(body) },
    );
  },

  setThreshold(id: string, threshold: number | null): Promise<PantryProductDetailResponse> {
    return apiFetch<PantryProductDetailResponse>(`/api/v1/pantry/products/${encodeURIComponent(id)}/threshold`, {
      method: 'PUT',
      body: JSON.stringify({ threshold }),
    });
  },

  setPrice(id: string, body: { price: number; quantity: number; unitId: string }): Promise<PantryProductDetailResponse> {
    return apiFetch<PantryProductDetailResponse>(`/api/v1/pantry/products/${encodeURIComponent(id)}/price`, {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },

  getAmendPreview(id: string, entryId: string): Promise<PantryAmendPreviewResponse> {
    return apiFetch<PantryAmendPreviewResponse>(
      `/api/v1/pantry/products/${encodeURIComponent(id)}/lots/${encodeURIComponent(entryId)}/amend-preview`,
    );
  },

  amendPurchase(id: string, entryId: string, quantity: number): Promise<PantryLotActionResponse> {
    return apiFetch<PantryLotActionResponse>(
      `/api/v1/pantry/products/${encodeURIComponent(id)}/lots/${encodeURIComponent(entryId)}/amend`,
      { method: 'POST', body: JSON.stringify({ quantity }) },
    );
  },
};
