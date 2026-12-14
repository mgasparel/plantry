import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { Link, MemoryRouter, Route, Routes } from 'react-router-dom';
import { catalogApi } from '../../api/slice2';
import { recipeApi, type CookLine } from '../../api/slice7';
import { initialRows, assembleDraft, placeRow, RecipeEditorPage } from './RecipeEditorPage';
import { useUpZone } from './CookIngredient';
import { cookChanges, RecipeCookPage } from './RecipeCookPage';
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
  it('targets the persisted ingredient after a nested recipe and ignores malformed anchors', async () => {
    vi.spyOn(recipeApi, 'editor').mockResolvedValue({
      originalServings: 2,
      hasPhoto: false,
      tagSuggestionEligible: false,
      includedByNames: [],
      servingUnitId: null,
      units: [],
      tags: [],
      locations: [],
      categories: [],
      groups: [],
      input: {
        name: 'Soup',
        defaultServings: 2,
        inclusions: [{ ordinal: 0, subRecipeId: 'sauce', subName: 'Sauce', servings: 1 }],
        lines: [
          { ordinal: 3, productId: 'salt', productName: 'Salt' },
          { ordinal: 7, productId: 'rice', productName: 'Rice' },
        ],
      },
    });
    const scroll = vi.fn();
    const previous = HTMLElement.prototype.scrollIntoView;
    HTMLElement.prototype.scrollIntoView = scroll;
    try {
      render(
        <QueryClientProvider client={new QueryClient()}>
          <MemoryRouter initialEntries={['/Recipes/soup/Edit#ingredient-7']}>
            <Link to="#ingredient-3">Salt link</Link>
            <Link to="#ingredient-3%ZZ">Malformed link</Link>
            <Routes>
              <Route path="/recipes/:id/edit" element={<RecipeEditorPage />} />
            </Routes>
          </MemoryRouter>
        </QueryClientProvider>,
      );
      const rice = await screen.findByRole('region', { name: 'Recipe row 3' });
      expect(rice).toHaveAttribute('id', 'ingredient-7');
      expect(rice).toHaveAttribute('data-highlighted', 'true');
      expect(scroll.mock.contexts).toEqual([rice]);
      fireEvent.click(screen.getByText('Salt link'));
      const salt = screen.getByRole('region', { name: 'Recipe row 2' });
      expect(scroll.mock.contexts).toEqual([rice, salt]);
      expect(rice).not.toHaveAttribute('data-highlighted');
      expect(salt).toHaveAttribute('data-highlighted', 'true');
      fireEvent.click(screen.getByText('Malformed link'));
      expect(salt).not.toHaveAttribute('data-highlighted');
      expect(scroll).toHaveBeenCalledTimes(2);
    } finally {
      HTMLElement.prototype.scrollIntoView = previous;
    }
  });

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

function renderCook(lines: CookLine[], hasDeclaredYield = true) {
  vi.spyOn(recipeApi, 'cook').mockResolvedValue({
    units: [{ id: 'g', name: 'g' }],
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
        hasDeclaredYield,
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

const product = {
  id: 'leaf',
  name: 'Lettuce',
  defaultUnitId: 'g',
  defaultUnitCode: 'g',
  categoryId: null,
  defaultLocationId: null,
  isParent: false,
  isVariant: false,
  trackStock: true,
  isArchived: false,
  score: 1,
  rankLabel: 'best',
};

describe('Cooking', () => {
  it('keeps the scaled display and server estimates until an edit, then respects substitute stock rules', async () => {
    renderCook([
      {
        ...line,
        displayQuantity: '⅓',
        displayUnitCode: 'cup',
        variantOptions: [
          {
            variantId: 'basil',
            variantName: 'Basil',
            availableQuantity: 10,
            unitCode: 'g',
            isCompatible: true,
            isAutoSelected: true,
          },
        ],
        substitutes: [
          {
            productId: 'leaf',
            productName: 'Lettuce',
            availableQuantity: 14,
            deductQuantity: 6,
            unitCode: 'g',
          },
        ],
      },
    ]);
    expect(await screen.findByText('⅓ cup')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: /Lettuce/ }));
    expect(screen.queryByText('Use it up')).not.toBeInTheDocument();
    expect(screen.getByText('will use ~6 g')).toBeVisible();
    fireEvent.change(screen.getByLabelText('Use Basil'), { target: { value: '13' } });
    expect(screen.getByText('13 g')).toBeVisible();
    expect(screen.queryByText('will use ~6 g')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Basil/ }));
    expect(screen.getByLabelText('Use Basil')).toHaveValue(10);
    expect(screen.getByRole('button', { name: 'Increase' })).toBeDisabled();
    fireEvent.click(screen.getByText('Undo'));
    expect(screen.getByText('⅓ cup')).toBeVisible();
  });

  it('retains edited quantities in skipped rows, distinguishes conversion gaps and disables skipped controls', async () => {
    renderCook([
      { ...line, isUseUpEligible: false, isUnitGap: true, stockQuantity: 4, stockUnitCode: 'ea' },
    ]);
    expect(await screen.findByText('4 ea on hand · no g↔ea conversion')).toBeVisible();
    expect(screen.getByText('Add conversion')).toHaveAttribute('href', '/catalog/products/basil');
    expect(screen.getByText('Some ingredients need a unit conversion.')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Increase' }));
    fireEvent.click(screen.getByText('Skip'));
    expect(screen.getByLabelText('Use Basil')).toBeDisabled();
    expect(screen.getByLabelText('Recipe totals')).toHaveTextContent('0ingredients1skipped');
    fireEvent.click(screen.getByText('Undo'));
    expect(screen.getByLabelText('Use Basil')).toHaveValue(10);
  });

  it('dismisses search, supports keyboard picks and edits added quantities without submitting prematurely', async () => {
    vi.spyOn(catalogApi, 'searchProducts').mockResolvedValue({ items: [product] });
    const confirm = vi.spyOn(recipeApi, 'confirm').mockRejectedValue(new Error('Error'));
    renderCook([]);
    const search = await screen.findByLabelText('Search products to add');
    fireEvent.change(search, { target: { value: 'lett' } });
    await screen.findByRole('option');
    fireEvent.keyDown(search, { key: 'Escape' });
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    fireEvent.keyDown(search, { key: 'ArrowDown' });
    expect(screen.getByRole('option', { selected: true })).toHaveTextContent('Lettuce');
    fireEvent.keyDown(search, { key: 'Enter' });
    expect(confirm).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Increase' }));
    expect(screen.getByLabelText('Added product quantity')).toHaveValue(2);
    fireEvent.click(screen.getByText('Confirm cook'));
    await waitFor(() =>
      expect(confirm).toHaveBeenCalledWith(
        'soup',
        expect.objectContaining({ addedLines: [{ productId: 'leaf', quantity: 2, unitId: 'g' }] }),
      ),
    );
    fireEvent.click(screen.getByText('Remove'));
    expect(screen.queryByLabelText('Added product quantity')).not.toBeInTheDocument();
  });

  it('offers only tracked leftovers, allows expiry overrides and clears storage from the request at zero', async () => {
    vi.spyOn(catalogApi, 'searchProducts').mockResolvedValue({
      items: [product, { ...product, id: 'salt', name: 'Salt', trackStock: false }],
    });
    const confirm = vi.spyOn(recipeApi, 'confirm').mockRejectedValue(new Error('Error'));
    renderCook([], false);
    expect(await screen.findByText('From your plan')).toBeVisible();
    fireEvent.click(screen.getByText('1 week'));
    expect(screen.getByText('1 week')).toHaveAttribute('aria-pressed', 'true');
    const expiry = screen.getByLabelText('Use by (optional)');
    expect(expiry).not.toHaveValue('');
    fireEvent.change(expiry, { target: { value: '2028-01-01' } });
    expect(screen.getByText('1 week')).toHaveAttribute('aria-pressed', 'false');
    fireEvent.click(screen.getByText('pick an existing pantry item…'));
    fireEvent.change(screen.getByLabelText('Search pantry items'), { target: { value: 'lett' } });
    fireEvent.click(await screen.findByRole('option'));
    expect(screen.getByText('Lettuce')).toBeVisible();
    fireEvent.change(screen.getByLabelText(/Storing leftovers/), { target: { value: '0' } });
    expect(screen.queryByText('1 week')).not.toBeInTheDocument();
    fireEvent.click(screen.getByText('Confirm cook'));
    await waitFor(() =>
      expect(confirm).toHaveBeenCalledWith(
        'soup',
        expect.objectContaining({
          storeYieldQuantity: 0,
          storeYieldExpiry: null,
          pickedYieldProductId: undefined,
        }),
      ),
    );
  });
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
    expect(
      await screen.findByRole('button', { name: 'Oat Milk 1000 g best', pressed: true }),
    ).toBeEnabled();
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
    expect(screen.getByText(/Using all 10/)).toBeVisible();
    fireEvent.click(screen.getByText('Undo'));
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
