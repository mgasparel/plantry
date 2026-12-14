import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { recipeApi, type Schema } from '../../api/slice7';
import { RecipesPage } from './RecipePages';

const soup: Schema['RecipeBrowseRow'] = {
  recipeId: 'soup',
  name: 'Soup',
  cookTimeMinutes: null,
  defaultServings: 4,
  createdAt: '2026-01-01',
  tagIds: ['red'],
  fullyCookable: false,
  fulfillmentPct: 50,
  inStockCount: 1,
  totalIngredientCount: 2,
  missingCount: 1,
  hasIngredientExpiringSoon: true,
  costPerServing: null,
  costCompleteness: 2,
  hasPhoto: false,
  ratedCount: 0,
  isPlated: true,
};

function Location() {
  return <output>{useLocation().search}</output>;
}

function browse() {
  const api = vi.spyOn(recipeApi, 'browse').mockResolvedValue({
    tags: [{ id: 'red', name: 'Red' }],
    currency: 'USD',
    cookableCount: 0,
    activeRecipeCount: 2,
    rows: [
      soup,
      {
        ...soup,
        recipeId: 'stew',
        name: 'Stew',
        tagIds: [],
        hasPhoto: true,
        costCompleteness: 1,
        costPerServing: 2,
        cookTimeMinutes: 30,
        ratedCount: 1,
        householdAvg: 4,
        myStars: 4,
        breakdown: [
          { userId: 'a', displayName: 'Al', initials: 'A', stars: 4, isCurrentUser: true },
        ],
      },
    ],
  });
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/recipes?scope=all&soon=true']}>
        <RecipesPage />
        <Location />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return api;
}

beforeEach(() => {
  const values = new Map<string, string>();
  vi.stubGlobal('localStorage', {
    getItem: (key: string) => values.get(key) ?? null,
    setItem: (key: string, value: string) => values.set(key, value),
  });
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

it('synchronizes all comparison headers with toolbar, URL and filtered API requests', async () => {
  localStorage.setItem('recipeView', 'grid');
  const api = browse();
  const table = await screen.findByRole('table', { name: 'Recipes' });
  const toolbar = screen.getByLabelText('Sort recipes');
  const columns = within(table).getAllByRole('columnheader');
  expect(columns[1]).toHaveAttribute('aria-sort', 'descending');
  expect(columns[5]).toHaveTextContent('Serves');
  expect(within(columns[5]!).queryByRole('button')).toBeNull();
  for (const [index, key, first] of [
    [0, 'name', false],
    [1, 'fulfillment', true],
    [2, 'cost', false],
    [3, 'cooktime', false],
    [4, 'rating', true],
  ] as const) {
    for (const desc of [first, !first]) {
      fireEvent.click(within(columns[index]!).getByRole('button'));
      expect(columns[index]).toHaveAttribute('aria-sort', desc ? 'descending' : 'ascending');
      expect(table.querySelectorAll('[aria-sort]')).toHaveLength(1);
      expect(toolbar).toHaveValue(key);
      expect(screen.getByLabelText(desc ? 'Sort ascending' : 'Sort descending')).toBeVisible();
      expect(screen.getByRole('status')).toHaveTextContent(
        'scope=all&soon=true&sort=' + key + '&desc=' + desc,
      );
    }
  }
  fireEvent.change(toolbar, { target: { value: 'recent' } });
  expect(table.querySelector('[aria-sort]')).toBeNull();
  fireEvent.change(toolbar, { target: { value: 'cost' } });
  fireEvent.click(screen.getByLabelText('Sort descending'));
  expect(columns[2]).toHaveAttribute('aria-sort', 'descending');
  await waitFor(() =>
    expect(api).toHaveBeenLastCalledWith('scope=all&soon=true&sort=cost&desc=true'),
  );
});

it('keeps data aligned and tag and rating actions independent in both layouts', async () => {
  browse();
  await screen.findByText('Soup');
  expect(screen.getAllByRole('article')).toHaveLength(2);
  fireEvent.click(screen.getByRole('button', { name: 'Red' }));
  expect(screen.getByLabelText('Filter by tag')).toHaveValue('red');
  fireEvent.click(screen.getByRole('radio', { name: 'Grid' }));
  expect(localStorage.getItem('recipeView')).toBe('grid');
  const soupRow = screen.getByRole('row', { name: /Soup/ });
  const stewRow = screen.getByRole('row', { name: /Stew/ });
  expect(within(soupRow).getByRole('link')).toHaveAttribute('href', '/recipes/soup');
  expect(
    within(soupRow)
      .getAllByRole('cell')
      .map((c) => c.textContent),
  ).toEqual(['50%1 of 2 in stock', '—', '—', '—', '4']);
  expect(within(stewRow).getByRole('link')).toHaveAttribute('href', '/recipes/stew');
  expect(stewRow.querySelector('img')).toHaveAttribute('src', '/api/v1/recipes/stew/photo');
  expect(stewRow).toHaveTextContent('≥ ');
  expect(stewRow).toHaveTextContent('30 min');
  fireEvent.click(within(stewRow).getByText(/4.0 household/));
  expect(screen.getByText('You · 4')).toBeVisible();
  fireEvent.change(screen.getByLabelText('Filter by tag'), { target: { value: '' } });
  fireEvent.click(within(soupRow).getByRole('button', { name: 'Red' }));
  expect(screen.getByLabelText('Filter by tag')).toHaveValue('red');
  fireEvent.click(screen.getByRole('radio', { name: 'Gallery' }));
  expect(localStorage.getItem('recipeView')).toBe('gallery');
  expect(screen.getByRole('link', { name: 'Stew' })).toBeVisible();
});
