import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import bowl from '../../components/ui/recipe-bowl.svg';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MealPlanPage } from './MealPlanPage';
import type { Week, Schema } from '../../api/slice8';

const date = '2026-06-15';
const cell = {
  date,
  slotId: 'dinner',
  meals: [],
  proposal: null,
  hardConflict: false,
  unfulfillable: false,
  missingTag: null,
};
const base: Week = {
  weekStart: date,
  prevWeekStart: '2026-06-08',
  nextWeekStart: '2026-06-22',
  thisWeekStart: date,
  weekLabel: 'June 15-21',
  days: [{ dateIso: date, dayName: 'Mon', dateLabel: '15', isToday: true }],
  slots: [{ id: 'dinner', label: 'Dinner', defaultAttendees: ['one'] }],
  members: [{ userId: 'one', displayName: 'Sam', initials: 'S' }],
  cells: [cell],
  hasEmptyCells: true,
  canShop: false,
  isHistoricalWeek: false,
  currency: 'CAD',
  confirmedCost: 2,
  confirmedPartial: false,
  projectedCost: 4,
  projectedPartial: true,
  budget: 15,
  budgetCurrency: 'USD',
  weights: { waste: 30, cost: 40, variety: 30 },
  hasWeightsOverride: false,
  insights: [],
  pendingCount: 0,
  acceptedCount: 0,
  acceptanceRejections: [],
  noPlatedRecipesAvailable: false,
  warning: null,
};
const dish: Schema['MealCardDishVm'] = {
  dishId: 'rice',
  kind: 'product',
  itemId: 'bag',
  name: 'Rice',
  servings: 1,
  cookedAt: null,
  quantity: 90,
  unitCode: 'g',
  hasPhoto: false,
  needsEatConfirm: true,
  hasResolvedRecipeName: false,
};
const meal: Schema['MealCellVm'] = {
  mealId: 'meal',
  note: null,
  dishNames: ['Rice'],
  effectiveAttendees: ['one'],
  showCookStrip: true,
  isToday: true,
  eatingTonight: 1,
  dishes: [dish],
};
function setup(week: Week) {
  const fetch = vi.fn().mockResolvedValueOnce(Response.json(week));
  vi.stubGlobal('fetch', fetch);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter>
        <MealPlanPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return fetch;
}
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});
describe('Meal plan', () => {
  const cooked = {
    ...dish, kind: 'recipe' as const, dishId: 'side', itemId: 'stew', name: 'Stew',
    servings: 2, hasResolvedRecipeName: true, cookedAt: date, cookedAtLocalTime: '7:15 pm',
  };
  const enrichment = {
    fulfillmentPercent: 100, totalCost: 4.35, costIsPartial: false, hasExpiringIngredients: true,
  };

  it('shows one cooked status with servings and local time even outside the cook window', async () => {
    const past = { ...meal, isToday: false, showCookStrip: false, dishes: [cooked], enrichment };
    setup({ ...base, cells: [{ ...cell, meals: [past] }] });
    const card = await screen.findByRole('article');
    expect(card.querySelector('img')).toHaveAttribute('src', bowl);
    const view = within(card);
    expect(view.getByText('Cooked')).toBeVisible();
    expect(view.getByText('2 srv')).toBeVisible();
    expect(view.getByText('7:15 pm')).toBeVisible();
    expect(view.queryByText('Use soon')).toBeNull();
    expect(view.queryByRole('link', { name: 'Cook' })).toBeNull();
    expect(view.getByRole('link', { name: 'Stew' })).toHaveAttribute('href', '/recipes/stew');
  });

  it('restores unfinished actions and use-soon after undoing only the product dish', async () => {
    const eaten = {
      ...dish, cookedAt: date, cookedAtLocalTime: '7:22 pm', consumedQuantity: 100,
      consumedUnitCode: 'g',
    };
    const finished = { ...meal, dishes: [cooked, eaten], enrichment };
    const mixed = { ...meal, dishes: [cooked, dish], enrichment };
    const fetch = setup({ ...base, cells: [{ ...cell, meals: [finished] }] });
    const view = within(await screen.findByRole('article'));
    expect(view.getByText('Cooked')).toBeVisible();
    expect(view.getByText('Eaten')).toBeVisible();
    expect(view.getByText('100 g')).toBeVisible();
    expect(view.getByText('7:22 pm')).toBeVisible();
    expect(view.queryByText('Use soon')).toBeNull();
    fetch.mockResolvedValueOnce(Response.json({ ...base, cells: [{ ...cell, meals: [mixed] }] }));
    fireEvent.click(view.getByRole('button', { name: 'Undo eat' }));
    expect(await view.findByRole('button', { name: 'Eat' })).toBeEnabled();
    expect(fetch.mock.calls[1]![0]).toContain('/meals/meal/dishes/rice/eat');
    expect(fetch.mock.calls[1]![1].method).toBe('DELETE');
    expect(view.getByText('Cooked')).toBeVisible();
    expect(view.getByText('Use soon')).toBeVisible();
    expect(view.queryByText('Eaten')).toBeNull();
  });

  it('prefers a recipe cover over a product source photo and falls back when it fails', async () => {
    const dishes = [
      { ...dish, hasPhoto: true, photoRecipeId: 'source' },
      { ...dish, kind: 'recipe' as const, dishId: 'side', itemId: 'stew', hasPhoto: true },
    ];
    setup({ ...base, cells: [{ ...cell, meals: [{ ...meal, dishes }] }] });
    const card = await screen.findByRole('article');
    const cover = card.querySelector('img')!;
    expect(cover).toHaveAttribute('src', '/api/v1/recipes/stew/photo');
    fireEvent.error(cover);
    expect(card.querySelector('img')).toHaveAttribute('src', bowl);
    expect(card.querySelector('img')).toHaveAttribute('alt', '');
  });

  it('uses the bowl on meal covers and recipe thumbnails but keeps pantry initials', async () => {
    const fetch = setup({ ...base, cells: [{ ...cell, meals: [meal] }] });
    const card = await screen.findByRole('article');
    expect(card.querySelector('img')).toHaveAttribute('src', bowl);
    fetch.mockResolvedValueOnce(Response.json({
      ...meal, date, dishes: [], slotDefaultAttendees: [], attendeesOverride: null,
    }));
    fireEvent.click(card);
    const search = await screen.findByRole('searchbox');
    fetch.mockResolvedValueOnce(Response.json([
      { kind: 'recipe', itemId: 'stew', name: 'Rice stew', defaultServings: 2 },
      dish,
    ]));
    fireEvent.change(search, { target: { value: 'Rice' } });
    const option = await screen.findByRole('button', { name: /Rice stew/ });
    expect(option.querySelector('img')).toHaveAttribute('src', bowl);
    const product = screen.getByRole('button', { name: /Rice Pantry item/ });
    expect(within(product).getByText('R')).toBeVisible();
    expect(product.querySelector('img')).toBeNull();
    fetch.mockResolvedValueOnce(Response.json(null));
    fireEvent.click(option);
    const editor = screen.getByRole('dialog');
    expect(editor.querySelector('img')).toHaveAttribute('src', bowl);
    expect(within(editor).getByText('Rice stew')).toBeVisible();
  });

  it('identifies today in the day strip and keeps the meal slot when jumping or scrolling', async () => {
    const days = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'].map((dayName, i) => ({
      dayName,
      dateLabel: String(i + 15),
      dateIso: '2026-06-' + (i + 15),
      isToday: i === 6,
    }));
    const fetch = setup({ ...base, days, cells: days.map((d) => ({ ...cell, date: d.dateIso })) });
    const calendar = await screen.findByRole('region', { name: 'Weekly meals' });
    // Give jsdom one logical unit per day so it can exercise day navigation.
    Object.defineProperties(calendar, {
      clientWidth: { value: 1 },
      scrollWidth: { value: days.length },
    });
    const changeSlot = vi.spyOn(calendar, 'scrollTop', 'set');
    fireEvent.scroll(calendar);
    fireEvent.click(screen.getByRole('button', { name: 'Jump to day from Mon' }));
    const nav = within(screen.getByRole('navigation', { name: 'Jump to day' }));
    const buttons = nav.getAllByRole('button');
    expect(buttons).toHaveLength(7);
    expect(nav.getByRole('button', { name: /Today 21, Sun/ }).getAttribute('aria-current')).toBe(
      'date',
    );
    const friday = nav.getByRole('button', { name: 'Show Fri 19' });
    fireEvent.click(friday);
    fireEvent.scroll(calendar);
    expect(friday).toHaveAttribute('aria-description', 'In view');
    expect(nav.getByRole('button', { name: 'Show Mon 15' })).not.toHaveAttribute(
      'aria-description',
    );
    expect(changeSlot).not.toHaveBeenCalled();
    expect(fetch).toHaveBeenCalledTimes(1);
  });
  it('keeps week navigation and review actions distinct and reports partially accepted batches', async () => {
    const fetch = setup({ ...base, pendingCount: 2 });
    const nav = within(await screen.findByRole('navigation', { name: 'Week navigation' }));
    expect(nav.getByRole('heading', { name: 'Meal Plan · June 15-21' })).toBeTruthy();
    expect(nav.getByRole('button', { name: 'Previous week' })).toBeTruthy();
    expect(nav.getByRole('button', { name: 'Next week' })).toBeTruthy();
    const pending = within(screen.getByRole('group', { name: 'Pending suggestions' }));
    expect(pending.getByText('2 suggestions')).toBeTruthy();
    expect(pending.getByRole('button', { name: 'Discard' })).toBeTruthy();
    fetch.mockResolvedValueOnce(
      Response.json({
        ...base,
        acceptedCount: 1,
        acceptanceRejections: [{ date, slotLabel: 'Dinner', reason: 'Slot already filled' }],
      }),
    );
    fireEvent.click(pending.getByRole('button', { name: 'Accept all' }));
    expect((await screen.findByRole('status')).textContent).toContain('Accepted 1');
    expect(screen.getByRole('alert').textContent).toContain('Dinner · Slot already filled');
    expect(screen.queryByRole('group', { name: 'Pending suggestions' })).toBeNull();
    expect(fetch.mock.calls[1]![0]).toContain('/weeks/' + date + '/proposals/accept-all');
  });
  it('groups by slot in calendar order and keeps default attendees separate from meal overrides', async () => {
    const tomorrow = '2026-06-16';
    const lunch = { ...cell, slotId: 'lunch' };
    const week = {
      ...base,
      days: [...base.days, { dateIso: tomorrow, dayName: 'Tue', dateLabel: '16', isToday: false }],
      slots: [{ id: 'lunch', label: 'Lunch', defaultAttendees: ['two'] }, ...base.slots],
      members: [...base.members, { userId: 'two', displayName: 'Jo', initials: 'J' }],
      cells: [
        { ...cell, date: tomorrow },
        { ...lunch, date: tomorrow },
        cell,
        { ...lunch, meals: [meal] },
      ],
    };
    const fetch = setup(week);
    const lunches = within(await screen.findByRole('region', { name: 'Lunch' }));
    const dinners = within(screen.getByRole('region', { name: 'Dinner' }));
    expect(lunches.getByText('Jo')).toBeTruthy();
    expect(within(lunches.getByRole('article')).getByText('Sam')).toBeTruthy();
    expect(dinners.getByText('Sam')).toBeTruthy();
    expect(dinners.queryByText('Jo')).toBeNull();
    expect(lunches.getAllByRole('region').map((r) => r.getAttribute('aria-label'))).toEqual([
      'Lunch ' + date,
      'Lunch ' + tomorrow,
    ]);
    expect(screen.getByText('Mon').closest('time')!.getAttribute('aria-current')).toBe('date');
    expect(screen.getByText('Tue').closest('time')!.hasAttribute('aria-current')).toBe(false);
    const target = dinners.getByRole('region', { name: 'Dinner ' + tomorrow });
    fetch.mockResolvedValueOnce(Response.json(week));
    fireEvent.click(within(target).getByText('Auto-fill'));
    await waitFor(() => expect(fetch).toHaveBeenCalledTimes(2));
    expect(fetch.mock.calls[1]![0]).toContain('/proposals/generate');
    expect(JSON.parse(fetch.mock.calls[1]![1].body)).toEqual({
      date: tomorrow,
      slotId: 'dinner',
      scope: 'cell',
    });
    await waitFor(() =>
      expect(
        (within(target).getByText('Auto-fill') as HTMLButtonElement).matches(':disabled'),
      ).toBe(false),
    );
    const data = new Map<string, string>();
    const dataTransfer = {
      setData: (key: string, value: string) => data.set(key, value),
      getData: (key: string) => data.get(key),
      types: ['application/x-plantry-meal'],
    };
    fetch.mockResolvedValueOnce(Response.json(week));
    fireEvent.dragStart(lunches.getByRole('article'), { dataTransfer });
    fireEvent.drop(lunches.getAllByRole('region')[0]!, { dataTransfer });
    fireEvent.drop(target, { dataTransfer });
    await waitFor(() => expect(fetch).toHaveBeenCalledTimes(3));
    expect(fetch.mock.calls[2]![0]).toContain('/meals/meal/move');
    expect(JSON.parse(fetch.mock.calls[2]![1].body)).toEqual({ date: tomorrow, slotId: 'dinner' });
  });
  it('uses server totals, shows the recipe creation route, and rejects only the selected suggestion', async () => {
    const proposal = {
      reasoning: 'Use the carrots',
      dishes: [
        {
          recipeId: 'soup',
          name: 'Soup',
          servings: 2,
          wasteContribution: 1,
          costContribution: 0,
          varietyContribution: 1,
          costCompleteness: 'Partial',
          metadataGaps: ['Cuisine unknown'],
        },
      ],
      enrichment: null,
    };
    const fetch = setup({ ...base, pendingCount: 1, cells: [{ ...cell, proposal }] });
    expect(
      await screen.findByRole('button', {
        name: 'Include suggestions in week cost',
        pressed: true,
      }),
    ).toBeTruthy();
    expect(screen.getByText('~$4.00')).toBeTruthy();
    expect(screen.getByText(/\$15.00 \/ wk/)).toBeTruthy();
    fireEvent.click(screen.getByText('Why this?'));
    expect(screen.getByText('Use the carrots')).toBeTruthy();
    fetch.mockResolvedValueOnce(
      Response.json({ ...base, cells: [{ ...cell, unfulfillable: true }] }),
    );
    fireEvent.click(screen.getByRole('button', { name: 'Reject' }));
    expect((await screen.findByText('Add a recipe')).getAttribute('href')).toBe('/recipes/new');
    expect(fetch.mock.calls[1]![0]).toContain('/proposals/reject');
    expect(JSON.parse(fetch.mock.calls[1]![1].body)).toEqual({ date, slotId: 'dinner' });
  });
  it('uses the selected server estimate and budget for each batch of suggestions', async () => {
    const week = { ...base, budgetCurrency: 'CAD', budget: '3.00' };
    const pending = { ...week, pendingCount: 1, projectedCost: '10.00' };
    const fetch = setup(week);
    const generate = async () => {
      fetch.mockResolvedValueOnce(Response.json(pending));
      fireEvent.click(screen.getByText('Auto-fill week'));
      expect(
        await screen.findByRole('button', {
          name: 'Include suggestions in week cost',
          pressed: true,
        }),
      ).toBeTruthy();
      expect(screen.getByText('~$10.00')).toBeTruthy();
      expect(screen.getByText('Over budget')).toBeTruthy();
    };
    expect(await screen.findByText('$2.00')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Include suggestions in week cost' })).toBeNull();
    await generate();
    fireEvent.click(screen.getByRole('button', { name: 'Include suggestions in week cost' }));
    expect(screen.getByText('$2.00')).toBeTruthy();
    expect(screen.queryByText('Over budget')).toBeNull();

    fetch.mockResolvedValueOnce(Response.json({ ...pending, pendingCount: 2, confirmedCost: 5 }));
    fireEvent.click(screen.getByText('Auto-fill week'));
    expect(await screen.findByText('$5.00')).toBeTruthy();
    expect(screen.getByText('Over budget')).toBeTruthy();

    fetch.mockResolvedValueOnce(Response.json(week));
    fireEvent.click(screen.getByText('Discard'));
    expect(await screen.findByLabelText('Week cost')).toBeTruthy();
    expect(screen.getByText('$2.00')).toBeTruthy();
    expect(screen.queryByText('Over budget')).toBeNull();
    await generate();
  });
  it.each([
    { budget: 1, budgetCurrency: 'USD', confirmedCost: 2 },
    { budget: 2, budgetCurrency: 'CAD', confirmedCost: 2 },
    { budget: null, budgetCurrency: null, confirmedCost: 2 },
    { budget: 1, budgetCurrency: 'CAD', confirmedCost: null },
  ])('omits warnings without a comparable excess: %o', async (amounts) => {
    setup({ ...base, ...amounts });
    expect(await screen.findByLabelText('Week cost')).toBeTruthy();
    expect(screen.queryByText('Over budget')).toBeNull();
  });
  it('persists the latest rebalanced priorities and budget before generating for today', async () => {
    const fetch = setup(base);
    fireEvent.click(await screen.findByRole('button', { name: 'Tune auto-fill' }));
    const tune = within(screen.getByRole('dialog'));
    const waste = tune.getByRole('slider', { name: 'waste' });
    fireEvent.change(waste, { target: { value: '72' } });
    expect((tune.getByRole('slider', { name: 'cost' }) as HTMLInputElement).value).toBe('16');
    expect((tune.getByRole('slider', { name: 'variety' }) as HTMLInputElement).value).toBe('12');
    const budget = tune.getByLabelText(/Week budget/);
    fireEvent.change(budget, { target: { value: '125' } });
    fetch
      .mockResolvedValueOnce(Response.json({ ...base, budget: 125 }))
      .mockResolvedValueOnce(Response.json({ ...base, budget: 125, pendingCount: 1 }));
    fireEvent.blur(budget);
    fireEvent.click(tune.getByText('Just today'));
    fireEvent.click(tune.getByText('Generate suggestions'));
    await screen.findByText('1 suggestion');
    expect(fetch).toHaveBeenCalledTimes(3);
    expect(fetch.mock.calls[1]![0]).toContain('/settings');
    expect(JSON.parse(fetch.mock.calls[1]![1].body)).toEqual({
      waste: 72,
      cost: 16,
      variety: 12,
      budget: 125,
    });
    expect(fetch.mock.calls[2]![0]).toContain('/proposals/generate');
    expect(JSON.parse(fetch.mock.calls[2]![1].body)).toEqual({
      scope: 'today',
      date,
      slotId: null,
    });
  });
  it('splits zero remainders, resets to app defaults, and keeps failed changes visible', async () => {
    const fetch = setup(base);
    fireEvent.click(await screen.findByRole('button', { name: 'Tune auto-fill' }));
    const tune = within(screen.getByRole('dialog'));
    const waste = tune.getByRole('slider', { name: 'waste' });
    fireEvent.change(waste, { target: { value: '100' } });
    fireEvent.change(waste, { target: { value: '49' } });
    expect((tune.getByRole('slider', { name: 'cost' }) as HTMLInputElement).value).toBe('25');
    expect((tune.getByRole('slider', { name: 'variety' }) as HTMLInputElement).value).toBe('26');
    fetch.mockResolvedValueOnce(Response.json({ detail: 'Rejected settings' }, { status: 422 }));
    fireEvent.click(tune.getByText('Reset'));
    await tune.findByText('Rejected settings');
    expect(JSON.parse(fetch.mock.calls[1]![1].body)).toEqual({
      waste: 60,
      cost: 20,
      variety: 20,
      budget: 0,
    });
    expect(fetch).toHaveBeenCalledTimes(2);
  });
  it('opens the editor from a card but leaves the recipe and cook links independent', async () => {
    const recipe = { ...dish, kind: 'recipe' as const, hasResolvedRecipeName: true };
    const fetch = setup({ ...base, cells: [{ ...cell, meals: [{ ...meal, dishes: [recipe] }] }] });
    const card = await screen.findByRole('article');
    card.addEventListener('click', (e) => e.preventDefault());
    fireEvent.click(within(card).getByText('Rice'));
    fireEvent.click(within(card).getByText('Cook'));
    expect(screen.queryByRole('dialog')).toBeNull();
    fetch.mockResolvedValueOnce(
      Response.json({
        ...meal,
        date,
        dishes: [],
        note: 'Lunch',
        slotDefaultAttendees: [],
        attendeesOverride: null,
      }),
    );
    fireEvent.click(card);
    await screen.findByDisplayValue('Lunch');
    fireEvent.click(screen.getByText('Cancel'));
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  it('retains the editor on rejection and saves an explicit empty attendee override', async () => {
    const fetch = setup(base);
    fetch.mockResolvedValueOnce(
      Response.json({
        date,
        mealId: null,
        dishes: [],
        note: null,
        slotDefaultAttendees: ['one'],
        attendeesOverride: null,
        slotLabel: 'Dinner',
        isEditing: false,
      }),
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Add meal' }));
    fireEvent.click(await screen.findByText('add a note instead'));
    fireEvent.change(screen.getByLabelText('Meal note'), { target: { value: 'Picnic' } });
    fireEvent.click(screen.getByLabelText('Sam'));
    fetch.mockResolvedValueOnce(Response.json({ detail: 'Rejected' }, { status: 422 }));
    fireEvent.click(screen.getByText('Save meal'));
    expect(await screen.findByText('Rejected')).toBeTruthy();
    expect(screen.getByDisplayValue('Picnic')).toBeTruthy();
    expect(JSON.parse(fetch.mock.calls[2]![1].body)).toMatchObject({
      mode: 'note',
      note: 'Picnic',
      att: [],
      attendeesOverridden: true,
    });
  });
  it('confirms a sliver, consumes the adjusted amount, and refreshes Shop availability', async () => {
    const fetch = setup({ ...base, cells: [{ ...cell, meals: [meal] }], canShop: true });
    fetch.mockResolvedValueOnce(
      Response.json({ productName: 'Rice', quantity: 90, onHand: 100, unitCode: 'g' }),
    );
    fireEvent.click(await screen.findByText('Eat'));
    fireEvent.click(await screen.findByText('Use it all'));
    const done = { ...dish, cookedAt: date, consumedQuantity: 100, consumedUnitCode: 'g' };
    fetch.mockResolvedValueOnce(
      Response.json({ ...base, cells: [{ ...cell, meals: [{ ...meal, dishes: [done] }] }] }),
    );
    fireEvent.click(screen.getByText('Confirm'));
    await screen.findByText('Undo eat');
    expect(JSON.parse(fetch.mock.calls[2]![1].body)).toEqual({ quantity: 100 });
    expect(screen.getByText('Eaten')).toBeVisible();
    expect(screen.getByText('100 g')).toBeVisible();
    expect(screen.queryByText('Cooked')).toBeNull();
    await waitFor(() =>
      expect(screen.getByRole('button', { name: 'Shop for week' }).hasAttribute('disabled')).toBe(
        true,
      ),
    );
  });
  it('opens the Use soon filter from the expiring ingredient insight', async () => {
    setup({
      ...base,
      insights: [
        {
          title: 'Expiring soon',
          body: 'Use your carrots',
          tone: 'warn',
          icon: 'clock',
          actionUrl: '/Recipes?filter=use-soon',
        },
      ],
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Hide insights' }));
    const link = screen.getByText('View recipes');
    expect(link.closest('aside')?.hasAttribute('inert')).toBe(true);
    expect(screen.queryByRole('link', { name: 'View recipes' })).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Show insights' }));
    fireEvent.click(screen.getByRole('button', { name: 'Show insights' }));
    expect(screen.getByRole('link', { name: 'View recipes' })).toBe(link);
    expect(link.closest('aside')?.hasAttribute('inert')).toBe(false);
    expect(link.getAttribute('href')).toBe('/recipes?soon=true');
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Hide insights' }));
    fireEvent.keyDown(link, { key: 'Escape' });
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Show insights' }));
  });
  it.each([
    ['0.0001', 100, 0.001],
    ['200', 100, 100],
    ['25.1239', 100, 25.124],
    ['200', 100.1239, 100.123],
  ] as const)(
    'bounds edited quantity %s for stock %s before sending',
    async (value, onHand, expected) => {
      const fetch = setup({ ...base, cells: [{ ...cell, meals: [meal] }], canShop: true });
      fetch.mockResolvedValueOnce(
        Response.json({ productName: 'Rice', quantity: 90, onHand, unitCode: 'g' }),
      );
      fireEvent.click(await screen.findByText('Eat'));
      const input = await screen.findByLabelText('Amount eaten (g)');
      fireEvent.change(input, { target: { value } });
      fireEvent.blur(input);
      expect((input as HTMLInputElement).value).toBe(String(expected));
      fetch.mockResolvedValueOnce(Response.json(base));
      fireEvent.click(screen.getByText('Confirm'));
      await waitFor(() => expect(fetch).toHaveBeenCalledTimes(3));
      expect(JSON.parse(fetch.mock.calls[2]![1].body)).toEqual({ quantity: expected });
    },
  );
  it('blocks out-of-range and over-precise product edits before posting', async () => {
    const fetch = setup(base);
    fetch.mockResolvedValueOnce(
      Response.json({
        date,
        mealId: null,
        dishes: [{ ...dish, unitId: 'kg', unitCode: 'kg', quantity: 1 }],
        note: null,
        slotDefaultAttendees: [],
        attendeesOverride: null,
        slotLabel: 'Dinner',
        isEditing: false,
      }),
    );
    // The initial editor requests a rollup immediately.
    fetch.mockResolvedValueOnce(
      Response.json({
        isNote: false,
        hasDishes: true,
        costIsPartial: false,
        displayCurrency: 'CAD',
      }),
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Add meal' }));
    const input = await screen.findByLabelText('Quantity');
    const save = screen.getByText('Save meal') as HTMLButtonElement;
    for (const value of ['0.0001', '1.2345', '1000000000']) {
      fireEvent.change(input, { target: { value } });
      expect(save.disabled).toBe(true);
      expect(screen.getByRole('alert').textContent).toContain('three decimal places');
    }
    for (const value of ['0.001', '999999999.999', '1.005']) {
      fireEvent.change(input, { target: { value } });
      expect(save.disabled).toBe(false);
    }
    fetch.mockResolvedValueOnce(Response.json(base));
    fireEvent.click(save);
    await waitFor(() => expect(fetch).toHaveBeenCalledTimes(4));
    expect(fetch.mock.calls[3]![0]).toContain('/meals');
    expect(JSON.parse(fetch.mock.calls[3]![1].body).dishes[0].quantity).toBe(1.005);
  });
});
