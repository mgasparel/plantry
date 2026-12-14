import { useState, useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import { planner, type Schema, type Week, type EditTarget, type Commit } from '../../api/slice8';
import { Badge, SegmentedControl } from '../../components/ui/Primitives';
import { ErrorMessage, useDebounced, primary, secondary, ghost } from '../recipes/RecipeShared';
import css from './MealPlan.module.css';

type Dish = Schema['EditorDishVm'];
type Props = { week: Week; target: EditTarget; commit: Commit };

export function MealEditor(props: Props) {
  const { week, target } = props;
  const editor = useQuery({
    queryKey: ['meal-plan', 'editor', week.weekStart, target],
    queryFn: () => planner(week.weekStart).editor(target),
    gcTime: 0,
  });
  if (editor.error) return <ErrorMessage error={editor.error} />;
  return editor.data ? <Editor {...props} initial={editor.data} /> : <p>Loading meal…</p>;
}

const minQuantity = 0.001;
const maxQuantity = 999_999_999.999;

function validQuantity(quantity: Dish['quantity']) {
  const amount = Number(quantity);
  return amount >= minQuantity && amount <= maxQuantity && Number(amount.toFixed(3)) === amount;
}

function requestDish(dish: Dish): Schema['DishJsonItem'] {
  const { kind, itemId, quantity, unitId, servings } = dish;
  return kind === 'product'
    ? { kind, itemId, quantity: Number(quantity), unitId }
    : { kind: 'recipe', itemId, servings: Number(servings) };
}

function Editor({ week, target, commit, initial }: Props & { initial: Schema['MealEditorVm'] }) {
  const [mode, setMode] = useState<'note' | 'dishes'>(initial.note != null ? 'note' : 'dishes');
  const [note, setNote] = useState(initial.note ?? '');
  const [att, setAtt] = useState(initial.attendeesOverride);
  const [dishes, setDishes] = useState(initial.dishes);
  const [search, setSearch] = useState('');
  const term = useDebounced(search.trim());
  const api = planner(week.weekStart);
  const hits = useQuery({
    queryKey: ['meal-plan', 'search', term],
    queryFn: () => api.search(term),
    enabled: term.length > 0 && mode === 'dishes',
  });
  const input = useMemo(
    () => ({ mode, dishes: mode === 'note' ? [] : dishes.map(requestDish) }),
    [mode, dishes],
  );
  const preview = useDebounced(input);
  const valid =
    mode === 'note'
      ? !!note.trim()
      : dishes.length > 0 &&
        dishes.every((d) =>
          d.kind === 'product'
            ? validQuantity(d.quantity) && !!d.unitId
            : Number.isInteger(Number(d.servings)) && Number(d.servings) > 0,
        );
  const rollup = useQuery({
    queryKey: ['meal-plan', 'preview', week.weekStart, preview],
    queryFn: () => api.preview(preview),
    enabled: valid && mode === 'dishes' && preview === input,
    retry: false,
  });
  const attendees = att ?? initial.slotDefaultAttendees;
  const update = (index: number, values: Partial<Dish>) =>
    setDishes(dishes.map((d, i) => (i === index ? { ...d, ...values } : d)));
  function add(hit: Schema['PlannerSearchHit']) {
    setDishes([
      ...dishes,
      {
        ...hit,
        kind: hit.kind === 'recipe' ? 'recipe' : 'product',
        ordinal: dishes.length,
        servings: hit.defaultServings,
        quantity: hit.quantity ?? 1,
      },
    ]);
    setSearch('');
  }
  return (
    <form
      className={css.form}
      onSubmit={(event) => {
        event.preventDefault();
        if (valid)
          commit((p) =>
            p.save({
              ...target,
              ...input,
              att,
              attendeesOverridden: att !== null,
              note: mode === 'note' ? note.trim() : null,
            }),
          );
      }}
    >
      <strong>
        {initial.slotLabel} · {initial.date}
      </strong>
      <SegmentedControl
        ariaLabel="Meal type"
        value={mode}
        onChange={setMode}
        options={[
          { value: 'dishes', label: 'Dishes' },
          { value: 'note', label: 'Note' },
        ]}
      />
      {mode === 'note' ? (
        <label>
          Meal note
          <textarea value={note} onChange={(e) => setNote(e.target.value)} required />
        </label>
      ) : (
        <>
          <label>
            Search recipes and products
            <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} />
          </label>
          {term && term === search.trim() && (
            <div className={css.stack}>
              <ErrorMessage error={hits.error} />
              {hits.isLoading && <span>Searching…</span>}
              {hits.data?.length === 0 && <span>No matches</span>}
              {hits.data?.map((hit) => (
                <button
                  key={hit.kind + hit.itemId}
                  type="button"
                  className={css.hit}
                  onClick={() => add(hit)}
                >
                  {hit.photoUrl && <img src={hit.photoUrl} alt="" width="48" height="48" />}
                  <span>
                    {hit.name}{' '}
                    <small>
                      {hit.kind === 'product'
                        ? 'Product · ' + hit.unitCode
                        : hit.isPlated
                          ? 'Plated recipe'
                          : 'Recipe'}
                    </small>
                    {hit.fulfillmentPercent != null && (
                      <small> · {hit.fulfillmentPercent}% on hand</small>
                    )}
                    {hit.costPerServing != null && (
                      <small> · {money(hit.costPerServing, week.currency)} / serving</small>
                    )}
                  </span>
                </button>
              ))}
            </div>
          )}
          {dishes.map((dish, index) => (
            <div className={css.panel} key={dish.itemId + index}>
              <div className={css.row}>
                <strong>{dish.name}</strong>
                <button
                  className={ghost}
                  type="button"
                  aria-label={'Remove ' + dish.name}
                  onClick={() => setDishes(dishes.filter((_, i) => i !== index))}
                >
                  Remove
                </button>
              </div>
              {dish.kind === 'product' ? (
                <div className={css.pair}>
                  <label>
                    Quantity
                    <input
                      type="number"
                      min={minQuantity}
                      max={maxQuantity}
                      step={minQuantity}
                      required
                      value={dish.quantity ?? ''}
                      onChange={(e) => update(index, { quantity: e.target.value })}
                    />
                  </label>
                  <label>
                    Unit
                    <select
                      value={dish.unitId ?? ''}
                      onChange={(e) => update(index, { unitId: e.target.value })}
                    >
                      {!dish.unitOptions?.some((u) => u.unitId === dish.unitId) && (
                        <option value={dish.unitId ?? ''}>
                          {dish.unitCode ?? 'Select a unit'}
                        </option>
                      )}
                      {dish.unitOptions?.map((u) => (
                        <option key={u.unitId} value={u.unitId}>
                          {u.code}
                        </option>
                      ))}
                    </select>
                  </label>
                  {!validQuantity(dish.quantity) && (
                    <small role="alert">
                      Use 0.001 to 999999999.999 with up to three decimal places.
                    </small>
                  )}
                </div>
              ) : (
                <>
                  <label>
                    Servings
                    <input
                      type="number"
                      min="1"
                      required
                      value={dish.servings}
                      onChange={(e) => update(index, { servings: e.target.value })}
                    />
                  </label>
                  {dish.fulfillmentPercent != null && (
                    <small>{dish.fulfillmentPercent}% on hand </small>
                  )}
                  {dish.costPerServing != null && (
                    <small>{money(dish.costPerServing, week.currency)} / serving</small>
                  )}
                </>
              )}
            </div>
          ))}
          {valid && preview === input && (
            <div aria-live="polite">
              <ErrorMessage error={rollup.error} />
              {rollup.data && <Summary data={rollup.data} currency={rollup.data.displayCurrency} />}
            </div>
          )}
        </>
      )}
      <div className={css.row}>
        <strong>Attendees</strong>
        {att === null ? (
          <Badge>Slot defaults</Badge>
        ) : (
          <button type="button" className={secondary} onClick={() => setAtt(null)}>
            Use slot defaults
          </button>
        )}
      </div>
      <div className={css.row}>
        {week.members.map((member) => (
          <label key={member.userId}>
            <input
              type="checkbox"
              checked={attendees.includes(member.userId)}
              onChange={(e) =>
                setAtt(
                  e.target.checked
                    ? [...attendees, member.userId]
                    : attendees.filter((id) => id !== member.userId),
                )
              }
            />{' '}
            {member.displayName}
          </label>
        ))}
      </div>
      <button type="submit" className={primary} disabled={!valid}>
        Save meal
      </button>
      {target.mealId && (
        <button
          type="button"
          className={ghost}
          onClick={() => commit((p) => p.clear(target.mealId!))}
        >
          Clear meal
        </button>
      )}
    </form>
  );
}

export function money(
  value: string | number | null | undefined,
  currency: string,
  partial = false,
) {
  return value == null
    ? 'Cost unknown'
    : currency + ' ' + Number(value).toFixed(2) + (partial ? ' (partial)' : '');
}

export function Summary({
  data,
  currency,
}: {
  data: Schema['MealFulfillmentVm'] | Schema['EditorRollupVm'];
  currency: string;
}) {
  return (
    <div className={css.row}>
      {data.fulfillmentPercent != null && (
        <Badge tone="accent">{data.fulfillmentPercent}% on hand</Badge>
      )}
      {'hasExpiringIngredients' in data && data.hasExpiringIngredients && (
        <Badge tone="warning">Use soon</Badge>
      )}
      <small>{money(data.totalCost, currency, data.costIsPartial)}</small>
    </div>
  );
}
