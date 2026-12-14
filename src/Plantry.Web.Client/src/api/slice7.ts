import type { QueryClient } from '@tanstack/react-query';
import type { components } from './schema';
import { apiFetch } from './client';

export type Schema = components['schemas'];
export type EditorLine = Schema['IngredientRowInput'];
export type Ingredient = Schema['IngredientItemView'];
export type CookLine = Schema['CookLineView'];
const root = '/api/v1/recipes';
const recipe = (id: string) => root + '/' + encodeURIComponent(id);
const json = (method: string, input: unknown) => ({ method, body: JSON.stringify(input) });

export const recipeApi = {
  browse: (filters: string) => apiFetch<Schema['RecipeBrowseResponse']>(root + '?' + filters),
  detail: (id: string, servings?: number) =>
    apiFetch<Schema['RecipeDetailResponse']>(
      recipe(id) + (servings ? '?servings=' + servings : ''),
    ),
  photo: (id: string) => recipe(id) + '/photo',
  rate: (id: string, stars: number) =>
    apiFetch<Schema['RecipeRatingView']>(
      recipe(id) + '/rating',
      stars ? json('PUT', { stars }) : { method: 'DELETE' },
    ),
  archive: (id: string) => apiFetch<void>(recipe(id) + '/archive', { method: 'POST' }),
  shop: (id: string, input: Schema['RecipeShopRequest']) =>
    apiFetch<Schema['RecipeShopResponse']>(recipe(id) + '/shop', json('POST', input)),
  nudge: (id: string, ripple: boolean) =>
    apiFetch<Schema['RecipeNudgeResponse']>(recipe(id) + '/diet-nudge?ripple=' + ripple),
  resolve: (id: string, removeTagId: string | null) =>
    apiFetch<void>(recipe(id) + '/diet-nudge', json('POST', { removeTagId })),
  editor: (id?: string) =>
    apiFetch<Schema['RecipeEditorResponse']>((id ? recipe(id) : root) + '/editor'),
  search: (term: string, excludeId?: string) =>
    apiFetch<Schema['RecipeChoice'][]>(
      root +
        '/search?q=' +
        encodeURIComponent(term) +
        (excludeId ? '&excludeId=' + encodeURIComponent(excludeId) : ''),
    ),
  suggest: (input: Schema['SuggestTagsRequest']) =>
    apiFetch<Schema['SuggestedTag'][]>(root + '/suggest-tags', json('POST', input)),
  check: (query: string) =>
    apiFetch<Schema['RecipeConversionCheck']>(root + '/check-conversion?' + query),
  save: (id: string | undefined, input: Schema['RecipeSaveRequest']) =>
    apiFetch<Schema['SavedRecipe']>(id ? recipe(id) : root, json(id ? 'PUT' : 'POST', input)),
  cook: (id: string, query: string) =>
    apiFetch<Schema['RecipeCookResponse']>(recipe(id) + '/cook?' + query),
  confirm: (id: string, input: Schema['RecipeCookInput']) =>
    apiFetch<void>(recipe(id) + '/cook', json('POST', input)),
};

export function refreshRecipes(client: QueryClient) {
  for (const key of [
    'recipes',
    'shopping',
    'pantry',
    'today',
    'take-stock',
    'tidy-up',
    'catalog',
    'settings',
    'meal-plan',
    'shell-nav-status',
  ]) {
    void client.invalidateQueries({ queryKey: [key], refetchType: 'none' });
  }
}
