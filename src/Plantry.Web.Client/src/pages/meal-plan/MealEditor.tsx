import { useState, useMemo } from 'react';
import { useQuery } from '@tanstack/react-query';
import { planner, type Schema, type Week, type EditTarget, type Commit } from '../../api/slice8';
import { Avatar, Icon, Pantry, money } from './PlannerUI';
import { ErrorMessage, useDebounced, primary, secondary } from '../recipes/RecipeShared';
import { RecipeThumbnail } from '../../components/ui/RecipeThumbnail';
import { recipeApi } from '../../api/slice7';
import css from './MealPlan.module.css';

type Dish = Schema['EditorDishVm'];
type Props = { week: Week; target: EditTarget; commit: Commit; close: () => void };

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

function Editor({
  week,
  target,
  commit,
  close,
  initial,
}: Props & { initial: Schema['MealEditorVm'] }) {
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
      className={css.editorForm}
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
      <div className={css.edBody}>
        <div className={css.edSect}>
          <div className={css.edSectHead}>
            <span className={css.esLabel}>Who's eating</span>
            <span className={css.spacer} />
            {att !== null && (
              <button
                type="button"
                title="Use slot defaults"
                aria-label="Use slot defaults"
                className={css.edAttNote}
                onClick={() => setAtt(null)}
              >
                overrides slot default
              </button>
            )}
          </div>
          <div className={css.edAtt}>
            {week.members.map((member, i) => {
              const on = attendees.includes(member.userId);
              return (
                <button
                  type="button"
                  key={member.userId}
                  aria-label={member.displayName}
                  aria-pressed={on}
                  className={css.edAttChip + ' ' + (on ? '' : css.off)}
                  onClick={() =>
                    setAtt(
                      on
                        ? attendees.filter((id) => id !== member.userId)
                        : [...attendees, member.userId],
                    )
                  }
                >
                  <Avatar member={member} index={i} />
                  {member.displayName}
                </button>
              );
            })}
          </div>
        </div>
        <div className={css.edSect}>
          <div className={css.edSectHead}>
            <span className={css.esLabel}>{mode === 'note' ? 'Note' : 'Dishes'}</span>
            <span className={css.spacer} />
            <div className={css.edNoteToggle}>
              or{' '}
              <button type="button" onClick={() => setMode(mode === 'note' ? 'dishes' : 'note')}>
                {mode === 'note' ? 'plan dishes instead' : 'add a note instead'}
              </button>
            </div>
          </div>
          {mode === 'note' ? (
            <>
              <div className={css.edNoteField}>
                <input
                  aria-label="Meal note"
                  placeholder="e.g. Takeout, Out of town…"
                  value={note}
                  onChange={(e) => setNote(e.target.value)}
                  required
                />
              </div>
              <div className={css.edNoteChips}>
                {['Takeout', 'Out of town', 'Leftovers', 'Dining out', 'Skip this meal'].map(
                  (preset) => (
                    <button type="button" key={preset} onClick={() => setNote(preset)}>
                      {preset}
                    </button>
                  ),
                )}
              </div>
            </>
          ) : (
            <>
              {!!dishes.length && (
                <div className={css.edDishes}>
                  {dishes.map((dish, i) => {
                    const product = dish.kind === 'product';
                    const amount = product ? dish.quantity : dish.servings;
                    const min = product ? minQuantity : 1;
                    const change = (next: string | number) =>
                      update(i, product ? { quantity: next } : { servings: next });
                    return (
                      <div className={css.edDish} key={dish.itemId + i}>
                        {product ? (
                          <span className={css.eddThumb + ' ' + css.letter}>{dish.name[0]}</span>
                        ) : (
                          <RecipeThumbnail
                            className={css.eddThumb}
                            src={dish.hasPhoto ? recipeApi.photo(dish.itemId) : null}
                          />
                        )}
                        <div className={css.eddMain}>
                          <div className={css.eddName}>{dish.name}</div>
                          <div className={css.eddMeta}>
                            {product && 'pantry item'}
                            {dish.fulfillmentPercent != null && (
                              <>
                                <Pantry value={dish.fulfillmentPercent} /> in pantry
                              </>
                            )}
                            {dish.costPerServing != null && (
                              <span>
                                {' '}
                                ·{' '}
                                {money(
                                  Number(dish.costPerServing) * Number(dish.servings),
                                  week.currency,
                                )}
                              </span>
                            )}
                          </div>
                        </div>
                        <div className={css.mpDishQty}>
                          <button
                            type="button"
                            aria-label={product ? 'Decrease quantity' : 'Fewer servings'}
                            onClick={() =>
                              change(Math.max(min, Number((Number(amount) - 1).toFixed(3))))
                            }
                            disabled={Number(amount) <= min}
                          >
                            −
                          </button>
                          <input
                            type="number"
                            aria-label={product ? 'Quantity' : 'Servings'}
                            min={min}
                            max={product ? maxQuantity : undefined}
                            step={product ? minQuantity : 1}
                            value={amount ?? ''}
                            required
                            onChange={(e) => change(e.target.value)}
                            style={{ width: Math.max(3, String(amount ?? '').length + 1) + 'ch' }}
                          />
                          <button
                            type="button"
                            aria-label={product ? 'Increase quantity' : 'More servings'}
                            onClick={() =>
                              change(Math.min(maxQuantity, Number((Number(amount) + 1).toFixed(3))))
                            }
                            disabled={Number(amount) >= maxQuantity}
                          >
                            +
                          </button>
                          {product ? (
                            <select
                              aria-label="Unit"
                              value={dish.unitId ?? ''}
                              onChange={(e) => update(i, { unitId: e.target.value })}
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
                          ) : (
                            <span>srv</span>
                          )}
                        </div>
                        <button
                          className={css.eddDel}
                          type="button"
                          aria-label={'Remove ' + dish.name}
                          onClick={() => setDishes(dishes.filter((_, index) => index !== i))}
                        >
                          <Icon name="trash" />
                        </button>
                        {product && !validQuantity(amount) && (
                          <small role="alert">
                            Use 0.001 to 999999999.999 with up to three decimal places.
                          </small>
                        )}
                      </div>
                    );
                  })}
                </div>
              )}
              <div className={css.dishSearch}>
                <div className={css.dsInput}>
                  <Icon name="search" />
                  <input
                    type="search"
                    aria-label="Search recipes and products"
                    placeholder="Search recipes or pantry items to add…"
                    value={search}
                    onChange={(e) => setSearch(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') e.preventDefault();
                      if (e.key === 'Escape' && search) {
                        e.preventDefault();
                        setSearch('');
                      }
                    }}
                  />
                </div>
                {term && term === search.trim() && (
                  <div className={css.dishMenu}>
                    <ErrorMessage error={hits.error} />
                    {hits.isLoading && <span>Searching…</span>}
                    {hits.data?.length === 0 && <span>No matches</span>}
                    {['recipe', 'product'].map((kind) => {
                      const group = hits.data?.filter((hit) => hit.kind === kind);
                      return group?.length ? (
                        <div key={kind}>
                          <div className={css.dmGroup}>
                            {kind === 'recipe' ? 'Recipes' : 'Pantry items'}
                          </div>
                          {group.map((hit) => (
                            <button
                              type="button"
                              className={css.dishOpt}
                              key={hit.itemId}
                              onClick={() => add(hit)}
                            >
                              {kind === 'recipe' ? (
                                <RecipeThumbnail className={css.doThumb} src={hit.photoUrl} />
                              ) : hit.photoUrl ? (
                                <img className={css.doThumb} alt="" src={hit.photoUrl} />
                              ) : (
                                <span aria-hidden="true" className={css.doThumb + ' ' + css.letter}>
                                  {hit.name[0]}
                                </span>
                              )}
                              <span className={css.doMain}>
                                <span className={css.doName}>
                                  {hit.name}
                                  {hit.isPlated && (
                                    <span role="img" title="Plated" aria-label="Plated">
                                      <Icon name="plate" />
                                    </span>
                                  )}
                                </span>
                                <span className={css.doSub}>
                                  {kind === 'product' ? (
                                    'Pantry item'
                                  ) : (
                                    <>
                                      {hit.fulfillmentPercent != null && (
                                        <>
                                          <Pantry value={hit.fulfillmentPercent} /> in pantry ·{' '}
                                        </>
                                      )}
                                      {hit.defaultServings} srv
                                      {hit.costPerServing != null &&
                                        ' · ' +
                                          money(
                                            Number(hit.costPerServing) *
                                              Number(hit.defaultServings),
                                            week.currency,
                                          )}
                                    </>
                                  )}
                                </span>
                              </span>
                            </button>
                          ))}
                        </div>
                      ) : null;
                    })}
                  </div>
                )}
              </div>
            </>
          )}
        </div>
      </div>
      <div className={css.edFoot}>
        <div className={css.edRollup} aria-live="polite">
          {mode === 'note' ? (
            <span className={css.errL}>A note keeps the slot — no dishes, no cost.</span>
          ) : !dishes.length ? (
            <span className={css.errL}>Add a dish to see fulfillment &amp; cost.</span>
          ) : (
            valid &&
            preview === input && (
              <>
                <ErrorMessage error={rollup.error} />
                {rollup.data && (
                  <>
                    {rollup.data.fulfillmentPercent != null && (
                      <>
                        <div>
                          <div className={css.errN}>
                            <Pantry value={rollup.data.fulfillmentPercent} />
                          </div>
                          <div className={css.errL}>in your pantry</div>
                        </div>
                        <div className={css.edDiv} />
                      </>
                    )}
                    <div>
                      <div className={css.errN + ' ' + css.mono}>
                        {money(
                          rollup.data.totalCost,
                          rollup.data.displayCurrency,
                          rollup.data.costIsPartial,
                        )}
                      </div>
                      <div className={css.errL}>est. cost</div>
                    </div>
                  </>
                )}
              </>
            )
          )}
        </div>
        <span className={css.spacer} />
        {target.mealId && (
          <button
            type="button"
            className={css.danger}
            onClick={() => commit((p) => p.clear(target.mealId!))}
          >
            Remove meal
          </button>
        )}
        <button type="button" className={secondary} onClick={close}>
          Cancel
        </button>
        <button type="submit" className={primary} disabled={!valid}>
          Save meal
        </button>
      </div>
    </form>
  );
}
