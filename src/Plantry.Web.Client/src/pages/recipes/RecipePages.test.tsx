import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { recipeApi, type CookLine } from '../../api/slice7';
import { initialRows, assembleDraft, placeRow } from './RecipeEditorPage';
import { cookChanges, useUpZone, RecipeCookPage } from './RecipeCookPage';
import { scaledAmount } from './RecipeShared';

const line: CookLine = {
  ingredientId: 'herb',
  lineKey: 'herb',
  pathKey: '',
  isInclusion: false,
  productId: 'basil',
  productName: 'Basil',
  groupHeading: null,
  scaledQuantity: 9,
  unitCode: 'g',
  isUntracked: false,
  isParent: false,
  variantOptions: [],
  availableQuantity: 10,
  isShortfall: false,
  isUnitGap: false,
  isUseUpEligible: true,
};
const nested = (pathKey: string) => ({
  ...line,
  pathKey,
  isInclusion: true,
  lineKey: pathKey + '|herb',
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

describe('Recipe authoring', () => {
  it('round trips mixed rows through reordering, supplying the stock and recipe units for conversions', () => {
    const rows = initialRows({
      lines: [
        {
          ordinal: 1,
          productId: 'rice',
          unitId: 'cup',
          defaultUnitId: 'g',
          conversionLeftAmount: 1,
          conversionRightAmount: 200,
        },
      ],
      inclusions: [{ ordinal: 0, subRecipeId: 'sauce', servings: 2 }],
    });
    expect(rows[0]).toHaveProperty('inclusion');
    const draft = assembleDraft({}, rows.reverse());
    expect(draft.lines).toMatchObject([
      { ordinal: 0, productId: 'rice', conversionLeftUnitId: 'cup', conversionRightUnitId: 'g' },
    ]);
    expect(draft.inclusions).toMatchObject([{ ordinal: 1, subRecipeId: 'sauce', servings: 2 }]);
  });
  it('moves ingredients and inclusions into the target section and preserves siblings on reload', () => {
    const rows = initialRows({
      lines: [
        { ordinal: 0, productId: 'salt', groupHeading: 'Sauce' },
        { ordinal: 2, productId: 'oil', groupHeading: 'Filling' },
        { ordinal: 3, productId: 'herbs', groupHeading: 'Filling' },
        { ordinal: 4, productId: 'water', groupHeading: null },
      ],
      inclusions: [{ ordinal: 1, subRecipeId: 'broth', groupHeading: 'Sauce', servings: 2 }],
    });
    const moved = placeRow(rows, 'line-0', 'line-2', false);
    const result = placeRow(moved, 'included-0', 'line-2', true);
    const draft = assembleDraft({}, result);
    expect(draft.lines).toMatchObject([
      { ordinal: 0, productId: 'water' },
      { ordinal: 1, productId: 'oil', groupHeading: 'Filling' },
      { ordinal: 2, productId: 'salt', groupHeading: 'Filling' },
      { ordinal: 3, productId: 'herbs', groupHeading: 'Filling' },
    ]);
    expect(draft.inclusions).toMatchObject([
      { ordinal: 4, subRecipeId: 'broth', groupHeading: 'Filling' },
    ]);
    expect(assembleDraft({}, initialRows(draft))).toEqual(draft);
    const ungrouped = placeRow(result, 'included-0', 'line-3', false);
    expect(assembleDraft({}, ungrouped).inclusions).toMatchObject([
      { ordinal: 0, groupHeading: '' },
    ]);
  });
  it('shows common kitchen fractions without losing unsupported amounts', () => {
    expect(scaledAmount(1.5, true)).toBe('1½');
    expect(scaledAmount(1.5, false)).toBe('1.5');
    expect(scaledAmount(0.42, true)).toBe('0.42');
  });
});

function renderCook(lines: CookLine[]) {
  vi.spyOn(recipeApi, 'cook').mockResolvedValue({
    units: [],
    cook: {
      recipeId: 'soup',
      recipeName: 'Soup',
      desiredServings: 2,
      defaultServings: 2,
      scale: 1,
      lines,
      inclusionGroups: [],
      yield: {
        productName: 'Soup',
        unitCode: 'servings',
        suggestedQuantity: 1,
        hasDeclaredYield: true,
        prefillHint: 'Eating one',
      },
    },
  });
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/recipes/soup/cook?plannedDishId=dish&eatingTonight=1']}>
        <Routes>
          <Route path="/recipes/:id/cook" element={<RecipeCookPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('Cooking', () => {
  it('labels converted variant stock with its recipe unit in the picker', async () => {
    renderCook([
      {
        ...line,
        isParent: true,
        productName: 'Plant Milk',
        isUseUpEligible: false,
        variantOptions: [
          {
            variantId: 'oat',
            variantName: 'Oat Milk',
            availableQuantity: 1000,
            unitCode: 'g',
            isCompatible: true,
            isAutoSelected: true,
          },
        ],
      },
    ]);
    expect(await screen.findByRole('option', { name: 'Oat Milk · 1000 g' })).toBeEnabled();
  });
  it('skips whole descendants, preserves similarly named siblings and scopes repeated ingredients', () => {
    const { count, changes } = cookChanges(
      [line, nested('a'), nested('a/b'), nested('aa'), nested('c')],
      {
        herb: { quantity: '6', selection: 'thai' },
        'a/b|herb': { quantity: '5' },
        'aa|herb': { quantity: '3', selection: 'sweet' },
        'c|herb': { skip: true },
      },
      ['a'],
    );
    expect(count).toBe(2);
    expect(changes).toEqual({
      quantityOverrides: { herb: 6 },
      inclusionQuantityOverrides: { 'aa|herb': 3 },
      pickerSelections: [{ ingredientId: 'herb', variantId: 'thai' }],
      inclusionPickerSelections: { 'aa|herb': 'sweet' },
      skippedInclusions: ['a'],
      skippedIngredientIds: [],
      skippedInclusionLineKeys: ['c|herb'],
    });
  });
  it('offers use-up only for a positive remainder within ten percent', () => {
    expect(useUpZone(0.5, 0.45)).toBe(true);
    expect(useUpZone(5, 4.49)).toBe(false);
    expect(useUpZone(5, 5)).toBe(false);
  });
  it('can undo use-up, caps quantity at stock, and submits the planned dish with leftovers', async () => {
    renderCook([line]);
    const confirm = vi.spyOn(recipeApi, 'confirm').mockRejectedValue(new Error('Pantry changed'));
    fireEvent.click(await screen.findByText('Use it up'));
    fireEvent.click(screen.getByText(/Using all 10/));
    const input = screen.getByLabelText('Use Basil') as HTMLInputElement;
    expect(input.value).toBe('9');
    fireEvent.change(input, { target: { value: '12' } });
    expect(input.value).toBe('10');
    fireEvent.click(screen.getByText('Confirm cook'));
    await waitFor(() =>
      expect(confirm).toHaveBeenCalledWith(
        'soup',
        expect.objectContaining({
          plannedDishId: 'dish',
          eatingTonight: 1,
          storeYieldQuantity: 1,
          quantityOverrides: { herb: 10 },
        }),
      ),
    );
    expect(await screen.findByRole('alert')).toHaveTextContent('Pantry changed');
  });
});
