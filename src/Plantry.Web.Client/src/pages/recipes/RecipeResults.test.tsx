import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import bowl from '../../components/ui/recipe-bowl.svg';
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
          {
            userId: 'a',
            displayName: 'Al',
            initials: 'A',
            stars: 4,
            isCurrentUser: true,
          },
        ],
      },
    ],
  });
  renderBrowse('scope=all&soon=true');
  return api;
}

function renderBrowse(search: string) {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/recipes?' + search]}>
        <RecipesPage />
        <Location />
      </MemoryRouter>
    </QueryClientProvider>,
  );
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

const empty: Schema['RecipeBrowseResponse'] = {
  tags: [{ id: 'red', name: 'Red' }],
  currency: 'USD',
  cookableCount: 0,
  activeRecipeCount: 1,
  rows: [],
};

it('offers creation when the household has tags but no active recipes', async () => {
  vi.spyOn(recipeApi, 'browse').mockResolvedValue({
    ...empty,
    activeRecipeCount: '0',
  });
  renderBrowse('q=fruit');
  expect(await screen.findByRole('link', { name: 'Create your first recipe' })).toHaveAttribute(
    'href',
    '/recipes/new',
  );
  expect(screen.queryByText('Show all recipes')).toBeNull();
});

it('explains an unfiltered plated collection and waits for All before showing results', async () => {
  const api = vi.spyOn(recipeApi, 'browse').mockResolvedValueOnce(empty);
  let finish!: (response: typeof empty) => void;
  api.mockReturnValueOnce(
    new Promise((resolve) => {
      finish = resolve;
    }),
  );
  renderBrowse('sort=name');
  expect(await screen.findByText('No plated recipes yet')).toBeVisible();
  fireEvent.click(screen.getByRole('button', { name: 'Show all recipes' }));
  expect(screen.queryByText('No plated recipes yet')).toBeNull();
  await waitFor(() => expect(api).toHaveBeenLastCalledWith('sort=name&scope=all'));
  expect(screen.queryByText('Clear filters')).toBeNull();
  finish({ ...empty, rows: [{ ...soup, isPlated: false }] });
  expect(await screen.findByRole('link', { name: 'Soup' })).toBeVisible();
});

it.each(['gallery', 'grid'])('broadens scope and clears only filters in %s', async (view) => {
  localStorage.setItem('recipeView', view);
  const api = vi
    .spyOn(recipeApi, 'browse')
    .mockResolvedValueOnce(empty)
    .mockResolvedValueOnce(empty)
    .mockResolvedValue({ ...empty, rows: [soup] });
  const query = 'q=fruit&tagId=red&soon=true&sort=cost&desc=false';
  renderBrowse(query);
  expect(await screen.findByText('No plated recipes match your filters')).toBeVisible();
  fireEvent.click(screen.getByRole('button', { name: 'Show all recipes' }));
  expect(screen.queryByText('Clear filters')).toBeNull();
  const clear = await screen.findByRole('button', { name: 'Clear filters' });
  expect(api).toHaveBeenLastCalledWith(query + '&scope=all');
  expect(screen.getByRole('status')).toHaveTextContent(query + '&scope=all');
  expect(screen.getByRole('searchbox')).toHaveValue('fruit');
  expect(screen.getByLabelText('Filter by tag')).toHaveValue('red');
  expect(screen.getByLabelText('Use soon')).toBeChecked();
  expect(screen.getByRole('radio', { name: 'All' })).toHaveAttribute('aria-checked', 'true');
  fireEvent.click(clear);
  expect(await screen.findByRole('link', { name: 'Soup' })).toBeVisible();
  expect(api).toHaveBeenLastCalledWith('sort=cost&desc=false&scope=all');
  expect(screen.getByRole('status')).toHaveTextContent('sort=cost&desc=false&scope=all');
  expect(screen.getByRole('searchbox')).toHaveValue('');
  expect(screen.getByLabelText('Filter by tag')).toHaveValue('');
  expect(screen.getByLabelText('Use soon')).not.toBeChecked();
  expect(screen.getByLabelText('Sort recipes')).toHaveValue('cost');
  expect(screen.getByRole(view === 'gallery' ? 'article' : 'table')).toBeVisible();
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
  fireEvent.click(
    within(screen.getAllByRole('article')[0]!).getByRole('button', {
      name: 'Red',
    }),
  );
  expect(screen.getByLabelText('Filter by tag')).toHaveValue('red');
  fireEvent.click(screen.getByRole('radio', { name: 'Grid' }));
  expect(localStorage.getItem('recipeView')).toBe('grid');
  const soupRow = screen.getByRole('row', { name: /Soup/ });
  const stewRow = screen.getByRole('row', { name: /Stew/ });
  expect(within(soupRow).getByRole('link')).toHaveAttribute('href', '/recipes/soup');
  expect(soupRow.querySelector('img')).toHaveAttribute('src', bowl);
  const soup = within(soupRow);
  const match = soup.getByRole('cell', { name: /Pantry match/ });
  expect(within(match).getByRole('progressbar', { name: 'Pantry match' })).toHaveValue(50);
  expect(within(match).getByText('50%')).toBeVisible();
  expect(within(match).getByText('1 of 2 in stock')).toBeVisible();
  for (const field of [/Cost per serving/, /Cook time/, /Rating/]) {
    expect(soup.getByRole('cell', { name: field })).toHaveTextContent('—');
  }
  expect(soup.getByRole('cell', { name: /Serves/ })).toHaveTextContent('4');
  expect(within(stewRow).getByRole('link')).toHaveAttribute('href', '/recipes/stew');
  expect(stewRow.querySelector('img')).toHaveAttribute('src', '/api/v1/recipes/stew/photo');
  fireEvent.error(stewRow.querySelector('img')!);
  expect(stewRow.querySelector('img')).toHaveAttribute('src', bowl);
  expect(stewRow).toHaveTextContent('≥ ');
  expect(stewRow).toHaveTextContent('30 min');
  fireEvent.click(within(stewRow).getByText(/4.0 household/));
  expect(screen.getByText('You · 4')).toBeVisible();
  fireEvent.change(screen.getByLabelText('Filter by tag'), {
    target: { value: '' },
  });
  fireEvent.click(within(soupRow).getByRole('button', { name: 'Red' }));
  expect(screen.getByLabelText('Filter by tag')).toHaveValue('red');
  fireEvent.click(screen.getByRole('radio', { name: 'Gallery' }));
  expect(localStorage.getItem('recipeView')).toBe('gallery');
  expect(screen.getByRole('link', { name: 'Stew' })).toBeVisible();
});

it('keeps desktop tag choices, card actions and the mobile picker in sync', async () => {
  const api = browse();
  const filters = within(await screen.findByRole('group', { name: 'Recipe tags' }));
  const reset = filters.getByRole('button', { name: 'All tags' });
  const tag = filters.getByRole('button', { name: 'Red' });
  const picker = screen.getByLabelText('Filter by tag');
  expect(reset).toHaveAttribute('aria-pressed', 'true');
  fireEvent.click(tag);
  expect(tag).toHaveAttribute('aria-pressed', 'true');
  expect(picker).toHaveValue('red');
  await waitFor(() => expect(api).toHaveBeenLastCalledWith('scope=all&soon=true&tagId=red'));
  fireEvent.click(reset);
  expect(picker).toHaveValue('');
  fireEvent.change(picker, { target: { value: 'red' } });
  expect(tag).toHaveAttribute('aria-pressed', 'true');
  fireEvent.click(tag);
  expect(reset).toHaveAttribute('aria-pressed', 'true');
  expect(picker).toHaveValue('');
  expect(screen.getByRole('status')).toHaveTextContent('scope=all&soon=true');
});

it('keeps gallery metadata for a single serving, a missing photo, and a failed photo', async () => {
  vi.spyOn(recipeApi, 'browse').mockResolvedValue({
    ...empty,
    rows: [
      { ...soup, defaultServings: '1' },
      {
        ...soup,
        name: 'Stew',
        recipeId: 'stew',
        hasPhoto: true,
        cookTimeMinutes: 30,
        costPerServing: 2,
        costCompleteness: 1,
      },
    ],
  });
  renderBrowse('');
  const [first, second] = await screen.findAllByRole('article');
  expect(within(first!).getByText('1 serving')).toBeVisible();
  expect(first).toHaveTextContent('Time —');
  expect(first).toHaveTextContent('Cost —');
  expect(first!.querySelector('img')).toBeNull();
  expect(second).toHaveTextContent('4 servings');
  expect(second).toHaveTextContent('30 min');
  expect(second).toHaveTextContent('≥ ');
  const photo = second!.querySelector('img')!;
  expect(photo).toHaveAttribute('src', '/api/v1/recipes/stew/photo');
  fireEvent.error(photo);
  expect(photo).not.toBeVisible();
  expect(within(second!).getByRole('link')).toHaveAttribute('href', '/recipes/stew');
});
