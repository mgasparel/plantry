import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { planner, type Change, type Commit, type Week } from '../../api/slice8';
import { refreshRecipes } from '../../api/slice7';
import { Card, PageHeader, Sheet, SegmentedControl } from '../../components/ui/Primitives';
import { ErrorMessage, primary, secondary, ghost } from '../recipes/RecipeShared';
import { MealEditor, money } from './MealEditor';
import { WeekGrid, type Panel } from './WeekGrid';
import css from './MealPlan.module.css';

export function MealPlanPage() {
  const [params] = useSearchParams();
  const start = params.get('week') || 'current';
  const { data, error } = useQuery({
    queryKey: ['meal-plan', start],
    queryFn: planner(start).read,
  });
  if (error)
    return (
      <>
        <ErrorMessage error={error} />
        <Link to="/meal-plan">This week</Link>
      </>
    );
  return data ? <Planner key={start} start={start} week={data} /> : <p>Loading week…</p>;
}

function Planner({ week, start }: { week: Week; start: string }) {
  const [, setParams] = useSearchParams();
  const client = useQueryClient();
  const [panel, setPanel] = useState<Panel | null>(null);
  const api = planner(week.weekStart);
  const update = useMutation({
    mutationFn: (action: Change) => action(api),
    onMutate: () => client.cancelQueries({ queryKey: ['meal-plan', start] }),
    onSuccess: (updated) => {
      refreshRecipes(client);
      client.setQueryData(['meal-plan', start], updated);
      setPanel(null);
    },
  });
  const shop = useMutation({ mutationFn: api.shop, onSuccess: () => refreshRecipes(client) });
  const busy = shop.isPending || update.isPending;
  const commit: Commit = (action) => {
    if (!busy) {
      shop.reset();
      update.mutate(action);
    }
  };
  function open(next: Panel | null) {
    if (!busy) {
      update.reset();
      setPanel(next);
    }
  }
  return (
    <>
      <PageHeader
        title="Meal Plan"
        eyebrow={week.weekLabel}
        actions={
          <div className={css.row}>
            <button
              className={secondary}
              disabled={busy}
              onClick={() => setParams({ week: week.prevWeekStart })}
            >
              Previous week
            </button>
            <button className={ghost} disabled={busy} onClick={() => setParams({})}>
              This week
            </button>
            <button
              className={secondary}
              disabled={busy}
              onClick={() => setParams({ week: week.nextWeekStart })}
            >
              Next week
            </button>
          </div>
        }
      />
      <fieldset className={css.main} disabled={busy} aria-busy={busy}>
        <Card>
          <div className={css.row}>
            <button
              className={primary}
              disabled={!week.hasEmptyCells}
              onClick={() => commit((p) => p.generate())}
            >
              Auto-fill week
            </button>
            {week.days.some((d) => d.isToday) && (
              <button
                className={secondary}
                onClick={() => commit((p) => p.generate(week.days.find((d) => d.isToday)!.dateIso))}
              >
                Auto-fill today
              </button>
            )}
            <button className={secondary} onClick={() => open({ type: 'tune' })}>
              Tune
            </button>
            <button
              className={secondary}
              disabled={!week.canShop || shop.isSuccess}
              onClick={() => {
                update.reset();
                shop.mutate();
              }}
            >
              Shop for week
            </button>
            {shop.data && (
              <span role="status">
                Added {shop.data.itemsAdded} items. <Link to="/shopping">View shopping list</Link>
              </span>
            )}
          </div>
          <ErrorMessage error={shop.error} />
          <Overview week={week} />
          {Number(week.pendingCount) > 0 && (
            <div className={css.row}>
              <strong>{week.pendingCount} pending</strong>
              <button className={primary} onClick={() => commit((p) => p.bulk('accept-all'))}>
                Accept all
              </button>
              <button className={secondary} onClick={() => commit((p) => p.bulk('discard'))}>
                Discard
              </button>
            </div>
          )}
          {week.noPlatedRecipesAvailable && (
            <p>
              No plated recipes available. <Link to="/recipes/new">Create a recipe</Link>
            </p>
          )}
          {Number(week.acceptedCount) > 0 && (
            <p role="status">Accepted {week.acceptedCount} meals.</p>
          )}
          {week.acceptanceRejections.map((r, index) => (
            <p key={index} role="alert">
              {r.date} · {r.slotLabel} · {r.reason}
            </p>
          ))}
          {week.warning && <p role="alert">{week.warning}</p>}
        </Card>
        {!panel && <ErrorMessage error={update.error} />}
        <WeekGrid week={week} open={open} commit={commit} />
        <div className={css.row}>
          <Link to="/settings/meal-slots">Manage slots</Link>
          <Link to="/settings/preferences">Dietary preferences</Link>
          <Link to="/settings/meal-planning">Planning defaults</Link>
        </div>
        {panel && (
          <Sheet
            open
            title={
              panel.type === 'edit'
                ? panel.target.mealId
                  ? 'Edit meal'
                  : 'Plan a meal'
                : panel.type === 'move'
                  ? 'Move meal'
                  : panel.type === 'eat'
                    ? 'Confirm amount'
                    : 'Tune week'
            }
            onClose={() => open(null)}
          >
            <ErrorMessage error={update.error} />
            {panel.type === 'edit' && (
              <MealEditor target={panel.target} week={week} commit={commit} />
            )}
            {panel.type === 'move' && (
              <div className={css.stack}>
                {week.days.map((day) => (
                  <div className={css.row} key={day.dateIso}>
                    <strong>
                      {day.dayName} {day.dateLabel}
                    </strong>
                    {week.slots.map((slot) => (
                      <button
                        key={slot.id}
                        className={secondary}
                        disabled={week.cells.some(
                          (c) =>
                            c.date === day.dateIso &&
                            c.slotId === slot.id &&
                            c.meals.some((m) => m.mealId === panel.mealId),
                        )}
                        onClick={() =>
                          commit((p) =>
                            p.move(panel.mealId, { date: day.dateIso, slotId: slot.id }),
                          )
                        }
                      >
                        {slot.label}
                      </button>
                    ))}
                  </div>
                ))}
              </div>
            )}
            {panel.type === 'eat' && <EatSheet {...panel} week={week} commit={commit} />}
            {panel.type === 'tune' && <Tune week={week} commit={commit} />}
          </Sheet>
        )}
      </fieldset>
    </>
  );
}

function Overview({ week }: { week: Week }) {
  const [mode, setMode] = useState<'confirmed' | 'projected'>('confirmed');
  const pending = Number(week.pendingCount) > 0;
  const projected = mode === 'projected' && pending;
  return (
    <>
      <div className={css.row}>
        {pending ? (
          <SegmentedControl
            ariaLabel="Week cost"
            value={mode}
            onChange={setMode}
            options={[
              { label: 'Confirmed', value: 'confirmed' },
              { label: 'Projected', value: 'projected' },
            ]}
          />
        ) : (
          <span>Week cost</span>
        )}
        <strong>
          {projected
            ? money(week.projectedCost, week.currency, week.projectedPartial)
            : money(week.confirmedCost, week.currency, week.confirmedPartial)}
        </strong>
        {week.budget != null && (
          <span>Budget {money(week.budget, week.budgetCurrency ?? week.currency)}</span>
        )}
      </div>
      {!week.isHistoricalWeek && (
        <details className={css.insights}>
          <summary>Plan insights ({week.insights.length})</summary>
          {week.insights.length === 0 && <p>No insights this week.</p>}
          {week.insights.map((insight, i) => (
            <p key={i}>
              <strong>{insight.title}</strong> {insight.body}{' '}
              {insight.actionUrl && (
                <Link to={insight.actionUrl.replace('/Recipes', '/recipes')}>View recipes</Link>
              )}
            </p>
          ))}
        </details>
      )}
    </>
  );
}

interface SheetProps {
  week: Week;
  commit: Commit;
}

function Tune({ week, commit }: SheetProps) {
  const [weights, setWeights] = useState(week.weights);
  const [budget, setBudget] = useState(String(week.budget ?? ''));
  const total = Number(weights.cost) + Number(weights.variety) + Number(weights.waste);
  return (
    <form
      className={css.form}
      onSubmit={(e) => {
        e.preventDefault();
        commit((p) => p.tune({ ...weights, budget: budget ? Number(budget) : null }));
      }}
    >
      <label>
        Week budget ({week.currency})
        <input
          type="number"
          min="0"
          step=".01"
          value={budget}
          onChange={(e) => setBudget(e.target.value)}
        />
      </label>
      <strong>{week.hasWeightsOverride ? 'Week weights' : 'Default weights'}</strong>
      {(['waste', 'cost', 'variety'] as const).map((key) => (
        <label key={key}>
          {key} · {weights[key]}%
          <input
            type="range"
            min="0"
            max="100"
            value={weights[key]}
            onChange={(e) => setWeights({ ...weights, [key]: Number(e.target.value) })}
          />
        </label>
      ))}
      <span>Total {total}% · Weights must add up to 100%</span>
      <button className={primary} disabled={total !== 100}>
        Save settings
      </button>
      <button type="button" className={secondary} onClick={() => commit((p) => p.reset())}>
        Reset to household defaults
      </button>
    </form>
  );
}

function EatSheet({
  week,
  mealId,
  dishId,
  commit,
}: SheetProps & { mealId: string; dishId: string }) {
  const { data, error } = useQuery({
    queryKey: ['meal-plan', 'eat', mealId, dishId],
    queryFn: () => planner(week.weekStart).eatSheet(mealId, dishId),
    gcTime: 0,
  });
  const [quantity, setQuantity] = useState<string>();
  if (error) return <ErrorMessage error={error} />;
  if (!data) return <p>Checking stock…</p>;
  const amount = quantity ?? String(data.quantity);
  return (
    <form
      className={css.form}
      onSubmit={(e) => {
        e.preventDefault();
        commit((p) => p.eat(mealId, dishId, Number(amount)));
      }}
    >
      <strong>{data.productName}</strong>
      <span>
        Planned {data.quantity} {data.unitCode} · On hand {data.onHand} {data.unitCode}
      </span>
      <label>
        Amount eaten ({data.unitCode})
        <input
          type="number"
          min="0"
          required
          step="any"
          value={amount}
          onChange={(e) => setQuantity(e.target.value)}
        />
      </label>
      <button className={secondary} type="button" onClick={() => setQuantity(String(data.onHand))}>
        Use all
      </button>
      <button className={primary} disabled={Number(amount) <= 0}>
        Confirm eat
      </button>
    </form>
  );
}
