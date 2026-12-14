import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { planner, type Change, type Commit, type Week } from '../../api/slice8';
import { refreshRecipes } from '../../api/slice7';
import { Badge, Sheet, SegmentedControl } from '../../components/ui/Primitives';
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
  const shop = useMutation({
    mutationFn: api.shop,
    onSuccess: () => refreshRecipes(client),
  });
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
  const today = week.days.find((day) => day.isToday);
  return (
    <fieldset className={css.main} disabled={busy} aria-busy={busy}>
      <div className={css.workspace}>
        <header className={css.toolbar}>
          <nav className={css.navigation} aria-label="Week navigation">
            <button
              className={secondary}
              aria-label="Previous week"
              title="Previous week"
              onClick={() => setParams({ week: week.prevWeekStart })}
            >
              <svg aria-hidden="true" width="16" height="16" viewBox="0 0 16 16">
                <path d="m10 3-5 5 5 5" stroke="currentColor" strokeWidth="1.75" fill="none" />
              </svg>
            </button>
            <h1 aria-label={'Meal Plan · ' + week.weekLabel}>{week.weekLabel}</h1>
            <button
              className={secondary}
              aria-label="Next week"
              title="Next week"
              onClick={() => setParams({ week: week.nextWeekStart })}
            >
              <svg aria-hidden="true" width="16" height="16" viewBox="0 0 16 16">
                <path d="m6 3 5 5-5 5" stroke="currentColor" strokeWidth="1.75" fill="none" />
              </svg>
            </button>
            <button className={ghost} onClick={() => setParams({})}>
              This week
            </button>
          </nav>
          <div className={css.actions}>
            <button
              className={secondary}
              disabled={!week.hasEmptyCells}
              onClick={() => commit((p) => p.generate())}
            >
              Auto-fill week
            </button>
            {today && (
              <button
                className={secondary}
                onClick={() => commit((p) => p.generate(today.dateIso))}
              >
                Auto-fill today
              </button>
            )}
            <button className={ghost} onClick={() => open({ type: 'tune' })}>
              Tune
            </button>
            <button
              className={primary}
              disabled={!week.canShop || shop.isSuccess}
              onClick={() => {
                update.reset();
                shop.mutate();
              }}
            >
              Shop for week
            </button>
          </div>
          <Overview week={week} />
          {shop.data && (
            <span role="status">
              Added {shop.data.itemsAdded} items. <Link to="/shopping">View shopping list</Link>
            </span>
          )}
          <ErrorMessage error={shop.error} />
          {week.noPlatedRecipesAvailable && (
            <p>
              No plated recipes available. <Link to="/recipes/new">Create a recipe</Link>
            </p>
          )}
          {Number(week.acceptedCount) > 0 && (
            <p role="status">
              Accepted {week.acceptedCount} {Number(week.acceptedCount) === 1 ? 'meal' : 'meals'}.
            </p>
          )}
          {week.acceptanceRejections.map((r, index) => (
            <p key={index} role="alert">
              {r.date} · {r.slotLabel} · {r.reason}
            </p>
          ))}
          {week.warning && <p role="alert">{week.warning}</p>}
        </header>
        {!panel && <ErrorMessage error={update.error} />}
        <WeekGrid week={week} open={open} commit={commit} />
        {Number(week.pendingCount) > 0 && (
          <div className={css.batch} role="group" aria-label="Pending suggestions">
            <strong aria-live="polite">{week.pendingCount} pending</strong>
            <button className={secondary} onClick={() => commit((p) => p.bulk('discard'))}>
              Discard
            </button>
            <button className={primary} onClick={() => commit((p) => p.bulk('accept-all'))}>
              Accept all
            </button>
          </div>
        )}
      </div>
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
                          p.move(panel.mealId, {
                            date: day.dateIso,
                            slotId: slot.id,
                          }),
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
  );
}

function WeekCost({ week, pending }: { week: Week; pending: boolean }) {
  const [mode, setMode] = useState<'confirmed' | 'projected'>('projected');
  const projected = pending && mode === 'projected';
  const cost = projected ? week.projectedCost : week.confirmedCost;
  const partial = projected ? week.projectedPartial : week.confirmedPartial;
  const budgetCurrency = week.budgetCurrency ?? week.currency;
  const overBudget =
    cost != null &&
    week.budget != null &&
    budgetCurrency === week.currency &&
    Number(cost) > Number(week.budget);
  return (
    <div className={css.cost}>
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
      <strong>{money(cost, week.currency, partial)}</strong>
      {week.budget != null && <span>Budget {money(week.budget, budgetCurrency)}</span>}
      {overBudget && <Badge tone="danger">Over budget</Badge>}
    </div>
  );
}

function Overview({ week }: { week: Week }) {
  const pending = Number(week.pendingCount) > 0;
  return (
    <div className={css.overview}>
      {/* Preserve the selection within a batch, reset it when the last suggestion clears. */}
      <WeekCost key={pending ? 'pending' : 'confirmed'} week={week} pending={pending} />
      {!week.isHistoricalWeek && (
        <details className={css.insights}>
          <summary>Plan insights ({week.insights.length})</summary>
          {week.insights.length === 0 && <p>No insights this week.</p>}
          {week.insights.map((insight, i) => (
            <p key={i}>
              <strong>{insight.title}</strong> {insight.body}{' '}
              {insight.actionUrl && (
                <Link
                  to={
                    insight.actionUrl === '/Recipes?filter=use-soon'
                      ? '/recipes?soon=true'
                      : '/recipes'
                  }
                >
                  View recipes
                </Link>
              )}
            </p>
          ))}
        </details>
      )}
    </div>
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
  // Conversion to the planned unit can yield a fractional thousandth. Never round
  // the ceiling above what is on hand, even when the user chooses Use all.
  const onHand = Number(data.onHand);
  const rounded = Number(onHand.toFixed(3));
  const maximum = rounded > onHand ? Number((rounded - 0.001).toFixed(3)) : rounded;
  const clamp = (value: number) => Math.min(maximum, Math.max(0.001, Number(value.toFixed(3))));
  const amount = quantity ?? String(clamp(Number(data.quantity)));
  const canConfirm = maximum >= 0.001 && amount !== '' && Number.isFinite(Number(amount));
  return (
    <form
      className={css.form}
      noValidate
      onSubmit={(e) => {
        e.preventDefault();
        if (canConfirm) commit((p) => p.eat(mealId, dishId, clamp(Number(amount))));
      }}
    >
      <strong>{data.productName}</strong>
      <span>
        Planned {data.quantity} {data.unitCode} · On hand {data.onHand} {data.unitCode}
      </span>
      <label htmlFor="eat-amount">Amount eaten ({data.unitCode})</label>
      <div className={css.stepper}>
        <button
          type="button"
          className={secondary}
          aria-label="Decrease quantity"
          disabled={Number(amount) <= 0.001}
          onClick={() => setQuantity(String(clamp(Number(amount) - 1)))}
        >
          -
        </button>
        <input
          id="eat-amount"
          type="number"
          min="0.001"
          max={maximum}
          required
          step="0.001"
          value={amount}
          onChange={(e) => setQuantity(e.target.value)}
          onBlur={() => {
            if (canConfirm) setQuantity(String(clamp(Number(amount))));
          }}
        />
        <button
          type="button"
          className={secondary}
          aria-label="Increase quantity"
          disabled={Number(amount) >= maximum}
          onClick={() => setQuantity(String(clamp(Number(amount) + 1)))}
        >
          +
        </button>
      </div>
      {maximum < 0.001 && (
        <span role="alert">Not enough stock remains to confirm this amount.</span>
      )}
      <button
        className={secondary}
        type="button"
        disabled={maximum < 0.001}
        onClick={() => setQuantity(String(maximum))}
      >
        Use all
      </button>
      <button className={primary} disabled={!canConfirm}>
        Confirm eat
      </button>
    </form>
  );
}
