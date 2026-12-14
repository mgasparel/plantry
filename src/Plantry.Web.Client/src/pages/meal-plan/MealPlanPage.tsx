import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { planner, type Change, type Commit, type Week } from '../../api/slice8';
import { refreshRecipes } from '../../api/slice7';
import { Icon, PlannerDialog, money } from './PlannerUI';
import { Tune } from './Tune';
import { Insights } from './Insights';
import { ErrorMessage, primary, secondary, ghost } from '../recipes/RecipeShared';
import { MealEditor } from './MealEditor';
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
  const [confirmed, setConfirmed] = useState(false);
  const api = planner(week.weekStart);
  const update = useMutation({
    mutationFn: (action: Change) => action(api),
    onMutate: () => client.cancelQueries({ queryKey: ['meal-plan', start] }),
    onSuccess: (updated) => {
      refreshRecipes(client);
      client.setQueryData(['meal-plan', start], updated);
      if (Number(updated.pendingCount) === 0) setConfirmed(false);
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
  const pending = Number(week.pendingCount) > 0;

  const projected = pending && !confirmed;
  const close = () => open(null);
  const edit = panel?.type === 'edit' ? panel.target : null;
  const day = week.days.find((d) => d.dateIso === edit?.date);
  return (
    <fieldset className={css.main} disabled={busy} aria-busy={busy}>
      <header className={css.planBar}>
        <nav className={css.wknav} aria-label="Week navigation">
          <button
            className={css.wknavBtn}
            aria-label="Previous week"
            title="Previous week"
            onClick={() => setParams({ week: week.prevWeekStart })}
          >
            <Icon name="left" />
          </button>
          <h1 className={css.wkLabel} aria-label={'Meal Plan · ' + week.weekLabel}>
            {week.weekLabel}
          </h1>
          <button
            className={css.wknavBtn}
            aria-label="Next week"
            title="Next week"
            onClick={() => setParams({ week: week.nextWeekStart })}
          >
            <Icon name="right" />
          </button>
          {week.weekStart !== week.thisWeekStart && (
            <button className={css.wkToday} onClick={() => setParams({})}>
              This week
            </button>
          )}
        </nav>
        <WeekCost
          week={week}
          projected={projected}
          toggle={pending ? () => setConfirmed(!confirmed) : undefined}
        />
        <div className={css.afSplit}>
          <button
            className={secondary + ' ' + css.soft}
            disabled={!week.hasEmptyCells}
            onClick={() => commit((p) => p.generate())}
          >
            <Icon name="spark" /> Auto-fill week
          </button>
          <button
            className={css.afCaret}
            aria-label="Tune auto-fill"
            title="Tune auto-fill"
            aria-expanded={panel?.type === 'tune'}
            aria-haspopup="dialog"
            onClick={() => open({ type: 'tune' })}
          >
            <Icon name="down" />
          </button>
          {panel?.type === 'tune' && (
            <Tune
              week={week}
              commit={commit}
              close={close}
              error={update.error}
              saved={(updated) => client.setQueryData(['meal-plan', start], updated)}
            />
          )}
        </div>
        <button
          className={primary + ' ' + css.shop}
          aria-label="Shop for week"
          disabled={!week.canShop || shop.isSuccess}
          onClick={() => {
            update.reset();
            shop.mutate();
          }}
        >
          <Icon name="shop" />
          Shop for {week.weekStart === week.thisWeekStart ? 'this' : 'that'} week
        </button>
      </header>
      <div className={css.notices}>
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

        {!panel && <ErrorMessage error={update.error} />}
      </div>
      <div className={css.planBody}>
        <div className={css.week}>
          <WeekGrid week={week} open={open} commit={commit} />
        </div>
        <Insights week={week} projected={projected} />
      </div>
      {pending && (
        <div className={css.pendingBar} role="group" aria-label="Pending suggestions">
          <span className={css.pendingIcon}>
            <Icon name="spark" />
          </span>
          <div className={css.pendingLabel} aria-live="polite">
            <b>
              {week.pendingCount} suggestion{Number(week.pendingCount) === 1 ? '' : 's'}
            </b>{' '}
            pending<span> review</span>
            <div className={css.pendingSub}>Accept individually, or apply the whole batch.</div>
          </div>
          <button className={ghost} onClick={() => commit((p) => p.bulk('discard'))}>
            Discard
          </button>
          <button className={primary} onClick={() => commit((p) => p.bulk('accept-all'))}>
            Accept all
          </button>
        </div>
      )}
      {panel && panel.type !== 'tune' && (
        <PlannerDialog
          kind={panel.type}
          close={close}
          title={
            panel.type === 'move'
              ? 'Move meal'
              : panel.type === 'eat'
                ? 'How much did you eat?'
                : (week.slots.find((s) => s.id === edit?.slotId)?.label ?? 'Plan a meal')
          }
          subtitle={
            edit
              ? new Date(edit.date + 'T12:00:00').toLocaleDateString('en-US', {
                  weekday: 'short',
                  month: 'short',
                  day: 'numeric',
                }) + (day?.isToday ? ' · Today' : '')
              : undefined
          }
        >
          <ErrorMessage error={update.error} />
          {panel.type === 'edit' && (
            <MealEditor target={panel.target} week={week} commit={commit} close={close} />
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

          {panel.type === 'eat' && (
            <EatSheet {...panel} week={week} commit={commit} close={close} />
          )}
        </PlannerDialog>
      )}
    </fieldset>
  );
}

function WeekCost({
  week,
  projected,
  toggle,
}: {
  week: Week;
  projected: boolean;
  toggle?: () => void;
}) {
  const cost = projected ? week.projectedCost : week.confirmedCost;
  const partial = projected ? week.projectedPartial : week.confirmedPartial;
  const budgetCurrency = week.budgetCurrency ?? week.currency;
  const overBudget =
    cost != null &&
    week.budget != null &&
    budgetCurrency === week.currency &&
    Number(cost) > Number(week.budget);
  const content = (
    <>
      <Icon name="shop" />
      <span>
        <b>{money(cost, week.currency, partial)}</b>
        {week.budget != null && ' / ' + money(week.budget, budgetCurrency)} / wk
        {toggle && (projected ? ' · incl. suggestions' : ' · confirmed')}
      </span>
      {overBudget && <span className={css.srOnly}>Over budget</span>}
    </>
  );
  return toggle ? (
    <button
      className={css.budgetChip + ' ' + (overBudget ? css.over : '')}
      aria-pressed={projected}
      aria-label="Include suggestions in week cost"
      title="Switch between confirmed and projected cost"
      onClick={toggle}
    >
      {content}
    </button>
  ) : (
    <div className={css.budgetChip + ' ' + (overBudget ? css.over : '')} aria-label="Week cost">
      {content}
    </div>
  );
}

interface SheetProps {
  week: Week;
  commit: Commit;
  close: () => void;
}

function EatSheet({
  week,
  close,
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
      <p className={css.hint}>
        {data.productName} · {data.onHand} {data.unitCode} on hand
      </p>
      <div className={css.quantity}>
        <label htmlFor="eat-amount">Quantity</label>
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
            aria-label={'Amount eaten (' + data.unitCode + ')'}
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
        <span className={css.hint}>{data.unitCode}</span>
      </div>
      {maximum < 0.001 && (
        <span role="alert">Not enough stock remains to confirm this amount.</span>
      )}
      {Number(amount) < maximum && (
        <button
          className={ghost}
          type="button"
          disabled={maximum < 0.001}
          onClick={() => setQuantity(String(maximum))}
        >
          Use it all
        </button>
      )}
      <div className={css.row}>
        <button className={primary} disabled={!canConfirm}>
          Confirm
        </button>
        <button className={ghost} type="button" onClick={close}>
          Cancel
        </button>
      </div>
    </form>
  );
}
