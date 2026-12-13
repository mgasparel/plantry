import { apiFetch } from './client';
import type { components } from './schema';

export type TidyUpPageResponse = components['schemas']['TidyUpPageResponse'];
export type TidyUpGroupDto = components['schemas']['TidyUpGroupDto'];
export type TidyUpFindingDto = components['schemas']['TidyUpFindingDto'];
export type DismissedTidyUpFindingDto = components['schemas']['DismissedTidyUpFindingDto'];

export type CatalogSearchResponse = components['schemas']['CatalogSearchResponse'];
export type CatalogSearchProductDto = components['schemas']['CatalogSearchProductDto'];
export type CatalogUnitsResponse = components['schemas']['CatalogUnitsResponse'];
export type CatalogUnitDto = components['schemas']['CatalogUnitDto'];
export type CreateUnitRequest = components['schemas']['CreateUnitRequest'];
export type UpdateUnitRequest = components['schemas']['UpdateUnitRequest'];
export type CatalogCategoriesResponse = components['schemas']['CatalogCategoriesResponse'];
export type CatalogCategoryDto = components['schemas']['CatalogCategoryDto'];
export type CreateCategoryRequest = components['schemas']['CreateCategoryRequest'];
export type CatalogLocationsResponse = components['schemas']['CatalogLocationsResponse'];
export type CatalogLocationDto = components['schemas']['CatalogLocationDto'];
export type CreateLocationRequest = components['schemas']['CreateLocationRequest'];
export type CatalogProductFormMetaResponse = components['schemas']['CatalogProductFormMetaResponse'];
export type CreateProductRequest = components['schemas']['CreateProductRequest'];
export type CatalogProductCreatedResponse = components['schemas']['CatalogProductCreatedResponse'];
export type CatalogProductDetailResponse = components['schemas']['CatalogProductDetailResponse'];
export type CatalogExpiryPolicyDto = components['schemas']['CatalogExpiryPolicyDto'];
export type UpdateProductRequest = components['schemas']['UpdateProductRequest'];
export type AddVariantRequest = components['schemas']['AddVariantRequest'];
export type AddSkuRequest = components['schemas']['AddSkuRequest'];
export type AddConversionRequest = components['schemas']['AddConversionRequest'];
export type AddSubstitutionRequest = components['schemas']['AddSubstitutionRequest'];
export type CatalogSubstitutionUpsertResponse = components['schemas']['CatalogSubstitutionUpsertResponse'];

export type SettingsMembersResponse = components['schemas']['SettingsMembersResponse'];
export type SettingsCurrencyResponse = components['schemas']['SettingsCurrencyResponse'];
export type SettingsTagsResponse = components['schemas']['SettingsTagsResponse'];
export type UpdateTagRequest = components['schemas']['UpdateTagRequest'];
export type SettingsMealSlotsResponse = components['schemas']['SettingsMealSlotsResponse'];
export type SettingsPreferencesResponse = components['schemas']['SettingsPreferencesResponse'];
export type SettingsMealPlanningResponse = components['schemas']['SettingsMealPlanningResponse'];
export type UpdateMealPlanningRequest = components['schemas']['UpdateMealPlanningRequest'];
export type SettingsPantryResponse = components['schemas']['SettingsPantryResponse'];
export type UpdatePantrySettingsRequest = components['schemas']['UpdatePantrySettingsRequest'];
export type SettingsExpiryResponse = components['schemas']['SettingsExpiryResponse'];
export type SettingsAiResponse = components['schemas']['SettingsAiResponse'];
export type SettingsStoreSubscriptionsResponse = components['schemas']['SettingsStoreSubscriptionsResponse'];
export type SettingsStoreSearchResponse = components['schemas']['SettingsStoreSearchResponse'];
export type StoreDirectoryMerchantDto = components['schemas']['StoreDirectoryMerchantDto'];

export const tidyUpApi = {
  get(): Promise<TidyUpPageResponse> {
    return apiFetch<TidyUpPageResponse>('/api/v1/tidy-up');
  },
  dismiss(detectorId: string, subjectId: string, factsFingerprint: string): Promise<TidyUpPageResponse> {
    return apiFetch<TidyUpPageResponse>('/api/v1/tidy-up/dismiss', {
      method: 'POST',
      body: JSON.stringify({ detectorId, subjectId, factsFingerprint }),
    });
  },
  restore(detectorId: string, subjectId: string): Promise<TidyUpPageResponse> {
    return apiFetch<TidyUpPageResponse>('/api/v1/tidy-up/restore', {
      method: 'POST',
      body: JSON.stringify({ detectorId, subjectId }),
    });
  },
};

export const catalogApi = {
  searchProducts(params: {
    q?: string;
    excludeId?: string;
    stockableOnly?: boolean;
    mode?: 'fuzzy' | 'contains';
    limit?: number;
  }): Promise<CatalogSearchResponse> {
    const sp = new URLSearchParams();
    if (params.q) sp.set('q', params.q);
    if (params.excludeId) sp.set('excludeId', params.excludeId);
    if (params.stockableOnly) sp.set('stockableOnly', 'true');
    if (params.mode) sp.set('mode', params.mode);
    if (params.limit) sp.set('limit', String(params.limit));
    const qs = sp.toString();
    return apiFetch<CatalogSearchResponse>(`/api/v1/catalog/search${qs ? `?${qs}` : ''}`);
  },

  listUnits(): Promise<CatalogUnitsResponse> {
    return apiFetch<CatalogUnitsResponse>('/api/v1/catalog/units');
  },
  createUnit(body: CreateUnitRequest): Promise<CatalogUnitDto> {
    return apiFetch<CatalogUnitDto>('/api/v1/catalog/units', {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },
  updateUnit(id: string, body: UpdateUnitRequest): Promise<CatalogUnitDto> {
    return apiFetch<CatalogUnitDto>(`/api/v1/catalog/units/${encodeURIComponent(id)}`, {
      method: 'PATCH',
      body: JSON.stringify(body),
    });
  },

  listCategories(sort?: string): Promise<CatalogCategoriesResponse> {
    const qs = sort ? `?sort=${encodeURIComponent(sort)}` : '';
    return apiFetch<CatalogCategoriesResponse>(`/api/v1/catalog/categories${qs}`);
  },
  createCategory(body: CreateCategoryRequest): Promise<CatalogCategoryDto> {
    return apiFetch<CatalogCategoryDto>('/api/v1/catalog/categories', {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },
  reorderCategories(ids: string[], sort?: string): Promise<CatalogCategoriesResponse> {
    return apiFetch<CatalogCategoriesResponse>('/api/v1/catalog/categories/order', {
      method: 'PUT',
      body: JSON.stringify({ ids, sort: sort || null }),
    });
  },
  archiveCategory(id: string): Promise<void> {
    return apiFetch<void>(`/api/v1/catalog/categories/${encodeURIComponent(id)}`, {
      method: 'DELETE',
    });
  },

  listLocations(): Promise<CatalogLocationsResponse> {
    return apiFetch<CatalogLocationsResponse>('/api/v1/catalog/locations');
  },
  createLocation(body: CreateLocationRequest): Promise<CatalogLocationDto> {
    return apiFetch<CatalogLocationDto>('/api/v1/catalog/locations', {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },
  archiveLocation(id: string): Promise<void> {
    return apiFetch<void>(`/api/v1/catalog/locations/${encodeURIComponent(id)}`, {
      method: 'DELETE',
    });
  },

  getProductMeta(): Promise<CatalogProductFormMetaResponse> {
    return apiFetch<CatalogProductFormMetaResponse>('/api/v1/catalog/products/meta');
  },
  createProduct(body: CreateProductRequest): Promise<CatalogProductCreatedResponse> {
    return apiFetch<CatalogProductCreatedResponse>('/api/v1/catalog/products', {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },
  getProduct(id: string): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(`/api/v1/catalog/products/${encodeURIComponent(id)}`);
  },
  updateProduct(id: string, body: UpdateProductRequest): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(`/api/v1/catalog/products/${encodeURIComponent(id)}`, {
      method: 'PUT',
      body: JSON.stringify(body),
    });
  },
  archiveProduct(id: string): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(`/api/v1/catalog/products/${encodeURIComponent(id)}/archive`, {
      method: 'POST',
    });
  },
  unarchiveProduct(id: string): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(`/api/v1/catalog/products/${encodeURIComponent(id)}/unarchive`, {
      method: 'POST',
    });
  },
  addVariant(id: string, body: AddVariantRequest): Promise<CatalogProductCreatedResponse> {
    return apiFetch<CatalogProductCreatedResponse>(`/api/v1/catalog/products/${encodeURIComponent(id)}/variants`, {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },
  makeVariant(id: string, parentProductId: string): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(`/api/v1/catalog/products/${encodeURIComponent(id)}/make-variant`, {
      method: 'POST',
      body: JSON.stringify({ parentProductId }),
    });
  },
  detachProduct(id: string): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(`/api/v1/catalog/products/${encodeURIComponent(id)}/detach`, {
      method: 'POST',
    });
  },
  addSku(id: string, body: AddSkuRequest): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(`/api/v1/catalog/products/${encodeURIComponent(id)}/skus`, {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },
  removeSku(id: string, skuId: string): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(
      `/api/v1/catalog/products/${encodeURIComponent(id)}/skus/${encodeURIComponent(skuId)}`,
      { method: 'DELETE' },
    );
  },
  addConversion(id: string, body: AddConversionRequest): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(`/api/v1/catalog/products/${encodeURIComponent(id)}/conversions`, {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },
  promoteConversion(id: string, conversionId: string): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(
      `/api/v1/catalog/products/${encodeURIComponent(id)}/conversions/${encodeURIComponent(conversionId)}/promote`,
      { method: 'POST' },
    );
  },
  removeConversion(id: string, conversionId: string): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(
      `/api/v1/catalog/products/${encodeURIComponent(id)}/conversions/${encodeURIComponent(conversionId)}`,
      { method: 'DELETE' },
    );
  },
  addSubstitution(id: string, body: AddSubstitutionRequest): Promise<CatalogSubstitutionUpsertResponse> {
    return apiFetch<CatalogSubstitutionUpsertResponse>(
      `/api/v1/catalog/products/${encodeURIComponent(id)}/substitutions`,
      { method: 'POST', body: JSON.stringify(body) },
    );
  },
  removeSubstitution(id: string, substitutionId: string): Promise<CatalogProductDetailResponse> {
    return apiFetch<CatalogProductDetailResponse>(
      `/api/v1/catalog/products/${encodeURIComponent(id)}/substitutions/${encodeURIComponent(substitutionId)}`,
      { method: 'DELETE' },
    );
  },
};

export const settingsApi = {
  getMembers(): Promise<SettingsMembersResponse> {
    return apiFetch<SettingsMembersResponse>('/api/v1/settings/members');
  },
  createInvite(email: string): Promise<SettingsMembersResponse> {
    return apiFetch<SettingsMembersResponse>('/api/v1/settings/members/invites', {
      method: 'POST',
      body: JSON.stringify({ email }),
    });
  },
  revokeInvite(id: string): Promise<SettingsMembersResponse> {
    return apiFetch<SettingsMembersResponse>(`/api/v1/settings/members/invites/${encodeURIComponent(id)}`, {
      method: 'DELETE',
    });
  },

  getCurrency(): Promise<SettingsCurrencyResponse> {
    return apiFetch<SettingsCurrencyResponse>('/api/v1/settings/currency');
  },
  updateCurrency(currency: string): Promise<SettingsCurrencyResponse> {
    return apiFetch<SettingsCurrencyResponse>('/api/v1/settings/currency', {
      method: 'PUT',
      body: JSON.stringify({ currency }),
    });
  },

  getTags(): Promise<SettingsTagsResponse> {
    return apiFetch<SettingsTagsResponse>('/api/v1/settings/tags');
  },
  createTag(name: string, category: string | null): Promise<SettingsTagsResponse> {
    return apiFetch<SettingsTagsResponse>('/api/v1/settings/tags', {
      method: 'POST',
      body: JSON.stringify({ name, category }),
    });
  },
  updateTag(id: string, body: UpdateTagRequest): Promise<SettingsTagsResponse> {
    return apiFetch<SettingsTagsResponse>(`/api/v1/settings/tags/${encodeURIComponent(id)}`, {
      method: 'PATCH',
      body: JSON.stringify(body),
    });
  },

  getMealSlots(): Promise<SettingsMealSlotsResponse> {
    return apiFetch<SettingsMealSlotsResponse>('/api/v1/settings/meal-slots');
  },
  createMealSlot(label: string): Promise<SettingsMealSlotsResponse> {
    return apiFetch<SettingsMealSlotsResponse>('/api/v1/settings/meal-slots', {
      method: 'POST',
      body: JSON.stringify({ label }),
    });
  },
  renameMealSlot(id: string, label: string): Promise<SettingsMealSlotsResponse> {
    return apiFetch<SettingsMealSlotsResponse>(`/api/v1/settings/meal-slots/${encodeURIComponent(id)}`, {
      method: 'PATCH',
      body: JSON.stringify({ label }),
    });
  },
  reorderMealSlots(ids: string[]): Promise<SettingsMealSlotsResponse> {
    return apiFetch<SettingsMealSlotsResponse>('/api/v1/settings/meal-slots/order', {
      method: 'PUT',
      body: JSON.stringify({ ids }),
    });
  },
  setMealSlotAttendees(id: string, memberIds: string[]): Promise<SettingsMealSlotsResponse> {
    return apiFetch<SettingsMealSlotsResponse>(`/api/v1/settings/meal-slots/${encodeURIComponent(id)}/attendees`, {
      method: 'PUT',
      body: JSON.stringify({ memberIds }),
    });
  },
  setMealSlotAutoPlan(id: string, enabled: boolean): Promise<SettingsMealSlotsResponse> {
    return apiFetch<SettingsMealSlotsResponse>(`/api/v1/settings/meal-slots/${encodeURIComponent(id)}/auto-plan`, {
      method: 'PUT',
      body: JSON.stringify({ enabled }),
    });
  },
  archiveMealSlot(id: string): Promise<SettingsMealSlotsResponse> {
    return apiFetch<SettingsMealSlotsResponse>(`/api/v1/settings/meal-slots/${encodeURIComponent(id)}`, {
      method: 'DELETE',
    });
  },

  getPreferences(): Promise<SettingsPreferencesResponse> {
    return apiFetch<SettingsPreferencesResponse>('/api/v1/settings/preferences');
  },
  setPreferenceStance(tagId: string, stance: string): Promise<SettingsPreferencesResponse> {
    return apiFetch<SettingsPreferencesResponse>('/api/v1/settings/preferences', {
      method: 'PUT',
      body: JSON.stringify({ tagId, stance }),
    });
  },
  resetPreferences(): Promise<SettingsPreferencesResponse> {
    return apiFetch<SettingsPreferencesResponse>('/api/v1/settings/preferences', {
      method: 'DELETE',
    });
  },

  getMealPlanning(): Promise<SettingsMealPlanningResponse> {
    return apiFetch<SettingsMealPlanningResponse>('/api/v1/settings/meal-planning');
  },
  updateMealPlanning(body: UpdateMealPlanningRequest): Promise<SettingsMealPlanningResponse> {
    return apiFetch<SettingsMealPlanningResponse>('/api/v1/settings/meal-planning', {
      method: 'PUT',
      body: JSON.stringify(body),
    });
  },

  getPantry(): Promise<SettingsPantryResponse> {
    return apiFetch<SettingsPantryResponse>('/api/v1/settings/pantry');
  },
  updatePantry(body: UpdatePantrySettingsRequest): Promise<SettingsPantryResponse> {
    return apiFetch<SettingsPantryResponse>('/api/v1/settings/pantry', {
      method: 'PUT',
      body: JSON.stringify(body),
    });
  },

  getExpiry(): Promise<SettingsExpiryResponse> {
    return apiFetch<SettingsExpiryResponse>('/api/v1/settings/expiry');
  },
  updateExpiry(afterFreezing: number, afterThawing: number): Promise<SettingsExpiryResponse> {
    return apiFetch<SettingsExpiryResponse>('/api/v1/settings/expiry', {
      method: 'PUT',
      body: JSON.stringify({ afterFreezing, afterThawing }),
    });
  },

  getAi(): Promise<SettingsAiResponse> {
    return apiFetch<SettingsAiResponse>('/api/v1/settings/ai');
  },
  updateAi(enabled: boolean): Promise<SettingsAiResponse> {
    return apiFetch<SettingsAiResponse>('/api/v1/settings/ai', {
      method: 'PUT',
      body: JSON.stringify({ enabled }),
    });
  },

  getStoreSubscriptions(): Promise<SettingsStoreSubscriptionsResponse> {
    return apiFetch<SettingsStoreSubscriptionsResponse>('/api/v1/settings/stores/subscriptions');
  },
  searchStores(postalCode: string, q?: string): Promise<SettingsStoreSearchResponse> {
    const sp = new URLSearchParams({ postalCode });
    if (q) sp.set('q', q);
    return apiFetch<SettingsStoreSearchResponse>(`/api/v1/settings/stores/search?${sp.toString()}`);
  },
  subscribeStore(externalRef: string, name: string, postalCode: string): Promise<SettingsStoreSubscriptionsResponse> {
    return apiFetch<SettingsStoreSubscriptionsResponse>('/api/v1/settings/stores/subscriptions', {
      method: 'POST',
      body: JSON.stringify({ externalRef, name, postalCode }),
    });
  },
  patchStoreSubscription(id: string, action: 'pause' | 'resume'): Promise<SettingsStoreSubscriptionsResponse> {
    return apiFetch<SettingsStoreSubscriptionsResponse>(
      `/api/v1/settings/stores/subscriptions/${encodeURIComponent(id)}`,
      { method: 'PATCH', body: JSON.stringify({ action }) },
    );
  },
  unsubscribeStore(id: string): Promise<SettingsStoreSubscriptionsResponse> {
    return apiFetch<SettingsStoreSubscriptionsResponse>(
      `/api/v1/settings/stores/subscriptions/${encodeURIComponent(id)}`,
      { method: 'DELETE' },
    );
  },
};
