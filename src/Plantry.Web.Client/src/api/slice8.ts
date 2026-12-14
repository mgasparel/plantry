import type { components } from './schema';
import { apiFetch } from './client';

export type Schema = components['schemas'];
export type Week = Schema['PlannerWeek'];
export type Cell = Schema['PlannerCell'];
export type EditTarget = Cell & { mealId?: string };
export type Change = (api: ReturnType<typeof planner>) => Promise<Week>;
export type Commit = (operation: Change) => void;

export function planner(week: string) {
  const base = '/api/v1/meal-plan/weeks/' + encodeURIComponent(week);
  const command = (path: string, body?: unknown, method = 'POST') =>
    apiFetch<Week>(base + path, { method, body: JSON.stringify(body) });
  const dish = (meal: string, id: string) => '/meals/' + meal + '/dishes/' + id + '/eat';
  return {
    read: () => apiFetch<Week>(base),
    editor: (target: EditTarget) =>
      apiFetch<Schema['MealEditorVm']>(base + '/editor?' + new URLSearchParams(target)),
    search: (q: string) =>
      apiFetch<Schema['PlannerSearchHit'][]>('/api/v1/meal-plan/search?q=' + encodeURIComponent(q)),
    preview: (input: Schema['RollupJsonInput']) =>
      apiFetch<Schema['EditorRollupVm']>(base + '/rollup-preview', {
        method: 'POST',
        body: JSON.stringify(input),
      }),
    save: (input: Schema['AssignJsonInput']) =>
      input.mealId ? command('/meals/' + input.mealId, input, 'PUT') : command('/meals', input),
    clear: (id: string) => command('/meals/' + id, undefined, 'DELETE'),
    move: (id: string, to: Cell) => command('/meals/' + id + '/move', to),
    generate: (date?: string, slotId?: string) =>
      command('/proposals/generate', {
        scope: slotId ? 'cell' : date ? 'today' : 'week',
        date: date ?? null,
        slotId: slotId ?? null,
      } satisfies Schema['PlannerGenerateRequest']),
    decide: (choice: 'accept' | 'reject', cell: Cell) => command('/proposals/' + choice, cell),
    bulk: (choice: 'accept-all' | 'discard') => command('/proposals/' + choice),
    tune: (input: Schema['PlannerSettingsRequest']) => command('/settings', input, 'PUT'),
    reset: () => command('/settings', undefined, 'DELETE'),
    eatSheet: (meal: string, id: string) =>
      apiFetch<Schema['PlannerEatSheet']>(base + dish(meal, id)),
    eat: (meal: string, id: string, quantity: number | null = null) =>
      command(dish(meal, id), { quantity }),
    undo: (meal: string, id: string) => command(dish(meal, id), undefined, 'DELETE'),
    shop: () => apiFetch<Schema['ShopForWeekResult']>(base + '/shop', { method: 'POST' }),
  };
}
