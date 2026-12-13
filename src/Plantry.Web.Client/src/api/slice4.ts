import { apiFetch } from './client';
import type { components } from './schema';

export type ShoppingResponse = components['schemas']['ShoppingResponse'];
export type ShoppingItemDto = components['schemas']['ShoppingItemDto'];
export type ShoppingCategoryGroupDto = components['schemas']['ShoppingCategoryGroupDto'];
export type PantrySuggestionDto = components['schemas']['PantrySuggestionDto'];
export type ShoppingUnitOptionDto = components['schemas']['ShoppingUnitOptionDto'];
export type ShoppingCategoryOptionDto = components['schemas']['ShoppingCategoryOptionDto'];
export type ShoppingProductSearchResponse = components['schemas']['ShoppingProductSearchResponse'];
export type ShoppingProductSearchHitDto = components['schemas']['ShoppingProductSearchHitDto'];

export type DealsBoardResponse = components['schemas']['DealsBoardResponse'];
export type StockUpAlertDto = components['schemas']['StockUpAlertDto'];
export type ActiveDealDto = components['schemas']['ActiveDealDto'];
export type DealGroupDto = components['schemas']['DealGroupDto'];
export type DealReviewResponse = components['schemas']['DealReviewResponse'];
export type DealReviewItemDto = components['schemas']['DealReviewItemDto'];
export type FlyerRailChapterDto = components['schemas']['FlyerRailChapterDto'];
export type DealReviewProductSearchResponse = components['schemas']['DealReviewProductSearchResponse'];
export type DealReviewProductHitDto = components['schemas']['DealReviewProductHitDto'];
export type DealReviewMutationResponse = components['schemas']['DealReviewMutationResponse'];
export type DealReviewBulkMutationResponse = components['schemas']['DealReviewBulkMutationResponse'];

export const shoppingApi = {
  get(): Promise<ShoppingResponse> {
    return apiFetch<ShoppingResponse>('/api/v1/shopping');
  },

  searchProducts(q: string, limit = 20): Promise<ShoppingProductSearchResponse> {
    const sp = new URLSearchParams();
    if (q.trim()) sp.set('q', q.trim());
    sp.set('limit', String(limit));
    return apiFetch<ShoppingProductSearchResponse>(`/api/v1/shopping/products/search?${sp.toString()}`);
  },

  addItem(body: {
    productId?: string | null;
    freeText?: string | null;
    quantity?: number | null;
    unitId?: string | null;
    note?: string | null;
  }): Promise<{ itemId: string }> {
    return apiFetch<{ itemId: string }>('/api/v1/shopping/items', {
      method: 'POST',
      body: JSON.stringify({
        productId: body.productId ?? null,
        freeText: body.freeText ?? null,
        quantity: body.quantity ?? null,
        unitId: body.unitId ?? null,
        note: body.note ?? null,
      }),
    });
  },

  updateItem(
    itemId: string,
    body: {
      updateQuantity?: boolean;
      quantity?: number | null;
      unitId?: string | null;
      updateNote?: boolean;
      note?: string | null;
      updateCategory?: boolean;
      categoryId?: string | null;
    },
  ): Promise<void> {
    return apiFetch<void>(`/api/v1/shopping/items/${encodeURIComponent(itemId)}`, {
      method: 'PATCH',
      body: JSON.stringify({
        updateQuantity: body.updateQuantity ?? false,
        quantity: body.quantity ?? null,
        unitId: body.unitId ?? null,
        updateNote: body.updateNote ?? false,
        note: body.note ?? null,
        updateCategory: body.updateCategory ?? false,
        categoryId: body.categoryId ?? null,
      }),
    });
  },

  deleteItem(itemId: string): Promise<void> {
    return apiFetch<void>(`/api/v1/shopping/items/${encodeURIComponent(itemId)}`, {
      method: 'DELETE',
    });
  },

  checkItem(itemId: string): Promise<void> {
    return apiFetch<void>(`/api/v1/shopping/items/${encodeURIComponent(itemId)}/check`, {
      method: 'POST',
    });
  },

  uncheckItem(itemId: string): Promise<void> {
    return apiFetch<void>(`/api/v1/shopping/items/${encodeURIComponent(itemId)}/check`, {
      method: 'DELETE',
    });
  },

  clearChecked(): Promise<{ clearedCount: number | string }> {
    return apiFetch<{ clearedCount: number | string }>('/api/v1/shopping/checked', {
      method: 'DELETE',
    });
  },
};

export const dealsApi = {
  getBoard(): Promise<DealsBoardResponse> {
    return apiFetch<DealsBoardResponse>('/api/v1/deals');
  },

  addToShopping(dealId: string, productId: string): Promise<void> {
    return apiFetch<void>(`/api/v1/deals/${encodeURIComponent(dealId)}/add-to-shopping`, {
      method: 'POST',
      body: JSON.stringify({ productId }),
    });
  },

  getReview(params: { flyer?: string | null; step?: number | null; dealId?: string | null }): Promise<DealReviewResponse> {
    const sp = new URLSearchParams();
    if (params.dealId) {
      sp.set('dealId', params.dealId);
    } else {
      if (params.flyer) sp.set('flyer', params.flyer);
      if (params.step) sp.set('step', String(params.step));
    }
    const qs = sp.toString();
    return apiFetch<DealReviewResponse>(`/api/v1/deals/review${qs ? `?${qs}` : ''}`);
  },

  searchReviewProducts(q: string): Promise<DealReviewProductSearchResponse> {
    return apiFetch<DealReviewProductSearchResponse>(
      `/api/v1/deals/review/products/search?q=${encodeURIComponent(q)}`,
    );
  },

  setStep1Check(dealId: string, isChecked: boolean): Promise<void> {
    return apiFetch<void>('/api/v1/deals/review/step1-check', {
      method: 'PUT',
      body: JSON.stringify({ dealId, isChecked }),
    });
  },

  confirm(dealId: string, ctx: { flyer?: string | null; step?: number | null }): Promise<DealReviewMutationResponse> {
    return apiFetch<DealReviewMutationResponse>(`/api/v1/deals/review/${encodeURIComponent(dealId)}/confirm`, {
      method: 'POST',
      body: JSON.stringify({ flyer: ctx.flyer ?? null, step: ctx.step ?? null }),
    });
  },

  correct(
    dealId: string,
    body: {
      productId?: string | null;
      newProductName?: string | null;
      newProductUnitId?: string | null;
      newProductCategoryId?: string | null;
      newProductDefaultLocationId?: string | null;
      flyer?: string | null;
      step?: number | null;
    },
  ): Promise<DealReviewMutationResponse> {
    return apiFetch<DealReviewMutationResponse>(`/api/v1/deals/review/${encodeURIComponent(dealId)}/correct`, {
      method: 'POST',
      body: JSON.stringify({
        productId: body.productId ?? null,
        newProductName: body.newProductName ?? null,
        newProductUnitId: body.newProductUnitId ?? null,
        newProductCategoryId: body.newProductCategoryId ?? null,
        newProductDefaultLocationId: body.newProductDefaultLocationId ?? null,
        flyer: body.flyer ?? null,
        step: body.step ?? null,
      }),
    });
  },

  reject(
    dealId: string,
    body: { flyer?: string | null; step?: number | null; rememberNegative?: boolean },
  ): Promise<DealReviewMutationResponse> {
    return apiFetch<DealReviewMutationResponse>(`/api/v1/deals/review/${encodeURIComponent(dealId)}/reject`, {
      method: 'POST',
      body: JSON.stringify({
        flyer: body.flyer ?? null,
        step: body.step ?? null,
        rememberNegative: body.rememberNegative ?? false,
      }),
    });
  },

  confirmAll(body: {
    flyer: string;
    step?: number | null;
    dealIds?: string[] | null;
    checklistCommit?: boolean;
  }): Promise<DealReviewBulkMutationResponse> {
    return apiFetch<DealReviewBulkMutationResponse>('/api/v1/deals/review/confirm-all', {
      method: 'POST',
      body: JSON.stringify({
        flyer: body.flyer,
        step: body.step ?? null,
        dealIds: body.dealIds ?? null,
        checklistCommit: body.checklistCommit ?? false,
      }),
    });
  },

  dismissAll(body: {
    flyer: string;
    step?: number | null;
    dealIds?: string[] | null;
  }): Promise<DealReviewBulkMutationResponse> {
    return apiFetch<DealReviewBulkMutationResponse>('/api/v1/deals/review/dismiss-all', {
      method: 'POST',
      body: JSON.stringify({
        flyer: body.flyer,
        step: body.step ?? null,
        dealIds: body.dealIds ?? null,
      }),
    });
  },
};
