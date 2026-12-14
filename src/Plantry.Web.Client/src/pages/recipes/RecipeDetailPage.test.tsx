import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { recipeApi, type Schema } from '../../api/slice7';
import { RecipeDetailPage } from './RecipeDetailPage';

const recipe: Schema['RecipeDetailResponse'] = {
  id: 'stew',
  name: 'Bean stew',
  defaultServings: 2,
  cookTimeMinutes: 15,
  source: 'Family collection',
  hasPhoto: true,
  tags: [{ id: 'one', name: 'Vegan' }],
  groups: [
    {
      heading: 'Base',
      items: [
        {
          ingredient: {
            productId: 'beans',
            productName: 'Beans',
            quantity: 120,
            unitCode: 'g',
            isUntracked: false,
            status: 4,
            expiresWithinDays: 1,
            unitMismatch: false,
            isFractionStyle: false,
            substituteNames: ['Chickpeas'],
          },
          inclusion: null,
        },
      ],
    },
  ],
  directions: [
    { kind: 1, text: 'Finish', stepNumber: 0 },
    { kind: 0, text: 'Simmer', stepNumber: 1 },
  ],
  overall: { fullyCookable: false, lowCount: 0, missingCount: 1 },
  pantry: { inStock: 2, tracked: 3, expiringSoon: 1, expired: 0 },
  cost: {
    amount: 1.25,
    completeness: 1,
    pricedCount: 2,
    costableCount: 3,
    missingPriceProductIds: ['stock'],
  },
  missingPriceIngredients: [{ productId: 'stock', productName: 'Stock' }],
  currency: 'USD',
  rating: {
    myStars: 0,
    showHouseholdLine: false,
    householdAvg: null,
    ratedCount: 0,
    memberCount: 1,
    includesMe: false,
    breakdown: [],
  },
  missingButton: { show: true, state: 0, pendingLines: 1 },
  allButton: null,
};

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

function renderDetail() {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/recipes/stew']}>
        <Routes>
          <Route path="/recipes/:id" element={<RecipeDetailPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

it('uses aggregate pantry counts, substitution and expiry information, and exposes partial prices', async () => {
  vi.spyOn(recipeApi, 'detail').mockResolvedValue(recipe);
  renderDetail();
  expect(await screen.findByRole('heading', { name: 'Bean stew' })).toBeVisible();
  expect(screen.getByRole('link', { name: 'Vegan' })).toHaveAttribute(
    'href',
    '/recipes?scope=all&tagId=one',
  );
  expect(screen.getByText('2 of 3')).toBeVisible();
  expect(screen.getByRole('progressbar')).toHaveAttribute('value', '2');
  expect(screen.getByText('Via substitute')).toBeVisible();
  expect(screen.getByText('Chickpeas')).toBeVisible();
  expect(screen.getByText('1 ingredient expiring soon')).toBeVisible();
  expect(screen.getByText('Partial cost')).toBeVisible();
  expect(screen.getByText(/≥ .*1\.25/)).toBeVisible();
  fireEvent.click(screen.getByText('Missing prices (1)'));
  expect(screen.getByText('Stock')).toBeVisible();
  expect(screen.getByText('Simmer')).toHaveTextContent('1Simmer');
});

it('changes amounts, total and cook target immediately and waits for new availability before shopping', async () => {
  vi.spyOn(recipeApi, 'detail')
    .mockResolvedValueOnce(recipe)
    .mockResolvedValue({
      ...recipe,
      pantry: { ...recipe.pantry, inStock: 1 },
      overall: { ...recipe.overall, lowCount: 1 },
      missingButton: { show: true, state: 0, pendingLines: 2 },
    });
  renderDetail();
  fireEvent.click(await screen.findByRole('button', { name: 'Increase servings' }));
  expect(screen.getByText('180 g')).toBeVisible();
  expect(screen.getByText(/≥ .*3\.75 total/)).toBeVisible();
  expect(screen.getByRole('link', { name: 'Cook' })).toHaveAttribute(
    'href',
    '/recipes/stew/cook?servings=3',
  );
  expect(screen.getByRole('button', { name: 'Add 1 missing' })).toBeDisabled();
  expect(await screen.findByText('1 of 3')).toBeVisible();
  expect(screen.getByText('1 low')).toBeVisible();
  expect(screen.getByRole('button', { name: 'Add 2 missing' })).toBeEnabled();
  expect(recipeApi.detail).toHaveBeenLastCalledWith('stew', 3);
});

it('does not imply stock or zero cost when there are no tracked or priced ingredients', async () => {
  vi.spyOn(recipeApi, 'detail').mockResolvedValue({
    ...recipe,
    groups: [],
    hasPhoto: false,
    pantry: { inStock: 0, tracked: 0, expiringSoon: 0, expired: 0 },
    overall: { fullyCookable: true, lowCount: 0, missingCount: 0 },
    cost: { ...recipe.cost, amount: null, pricedCount: 0, completeness: 2 },
    missingButton: null,
  });
  renderDetail();
  expect(await screen.findByText('No tracked ingredients')).toBeVisible();
  expect(screen.queryByRole('progressbar')).toBeNull();
  expect(screen.getByText('Unavailable')).toBeVisible();
  expect(screen.queryByText(/total/)).toBeNull();
});
