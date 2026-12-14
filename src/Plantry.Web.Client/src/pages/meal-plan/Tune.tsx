import { useRef, useState } from 'react';
import { planner, type Commit, type Week } from '../../api/slice8';
import { ErrorMessage, primary } from '../recipes/RecipeShared';
import { Icon, PlannerDialog, symbol } from './PlannerUI';
import css from './MealPlan.module.css';

const priorities = ['waste', 'cost', 'variety'] as const;
type Priority = (typeof priorities)[number];
const colors = {
  waste: 'oklch(0.62 0.13 150)',
  cost: 'oklch(0.62 0.13 70)',
  variety: 'oklch(0.62 0.13 255)',
};

function rebalance(weights: Week['weights'], key: Priority, amount: number) {
  const others = priorities.filter((k) => k !== key);
  const a = others[0]!,
    b = others[1]!;
  const sum = Number(weights[a]) + Number(weights[b]);
  const remainder = 100 - amount;
  const first =
    sum === 0 ? Math.floor(remainder / 2) : Math.round((remainder * Number(weights[a])) / sum);
  return { ...weights, [key]: amount, [a]: first, [b]: remainder - first };
}

export function Tune({
  week,
  commit,
  close,
  error,
  saved,
}: {
  week: Week;
  commit: Commit;
  close: () => void;
  error: Error | null;
  saved: (updated: Week) => void;
}) {
  const [weights, setWeights] = useState(week.weights);
  const [budget, setBudget] = useState(String(week.budget ?? 0));
  const [todayOnly, setTodayOnly] = useState(false);
  const today = week.days.find((d) => d.isToday);
  const [failure, setFailure] = useState<Error | null>(null);
  const draft = { ...weights, budget: Number(budget) };
  // A blur and a click on Generate can happen in one turn. Serialize writes and
  // share the last promise so generation always waits for the precise draft.
  const queue = useRef({ key: JSON.stringify(draft), promise: Promise.resolve() });
  function persist(next = draft) {
    const key = JSON.stringify(next);
    if (key === queue.current.key) return queue.current.promise;
    const promise = queue.current.promise
      .catch(() => {})
      .then(async () => {
        setFailure(null);
        try {
          saved(await planner(week.weekStart).tune(next));
        } catch (cause) {
          if (queue.current.key === key) {
            queue.current.key = '';
            setFailure(cause as Error);
          }
          throw cause;
        }
      });
    queue.current = { key, promise };
    // Autosave errors stay in the popover. Submit also receives the rejection.
    void promise.catch(() => {});
    return promise;
  }
  function reset() {
    const defaults = { waste: 60, cost: 20, variety: 20 };
    setWeights(defaults);
    setBudget('0');
    setTodayOnly(false);
    persist({ ...defaults, budget: 0 });
  }
  return (
    <PlannerDialog
      title="Tune auto-fill"
      kind="tune"
      close={() => {
        if (failure) close();
        else void persist().then(close, () => {});
      }}
    >
      <form
        onSubmit={(e) => {
          e.preventDefault();
          commit(async (p) => {
            await persist();
            return p.generate(todayOnly ? today?.dateIso : undefined);
          });
        }}
      >
        <div className={css.tuneHead}>
          <h4>Tune the auto-fill</h4>
        </div>
        <p className={css.tuneSub}>
          Optional. Plantry leans on using up expiring stock by default.
        </p>
        {week.hasWeightsOverride && (
          <p className={css.tuneSub}>Using priorities saved for this week.</p>
        )}
        <div className={css.tuneSectLabel}>
          Planning priorities
          <span className={css.spacer} />
          <button
            className={css.reset}
            type="button"
            title="Reset to default priorities and clear budget"
            onClick={reset}
          >
            Reset
          </button>
        </div>
        {priorities.map((k) => (
          <label className={css.wtRow} key={k}>
            <span className={css.wtName}>
              <span className={css.wtDot} style={{ background: colors[k] }} />
              {k}
            </span>
            <input
              type="range"
              min={0}
              max={100}
              aria-label={k}
              style={{
                background:
                  'linear-gradient(90deg, ' +
                  colors[k] +
                  ' ' +
                  weights[k] +
                  '%, var(--color-surface-2) ' +
                  weights[k] +
                  '%)',
              }}
              onPointerUp={() => persist()}
              onKeyUp={() => persist()}
              onBlur={() => persist()}
              aria-valuetext={weights[k] + '%'}
              value={weights[k]}
              onChange={(e) => setWeights(rebalance(weights, k, e.target.valueAsNumber))}
            />
            <span className={css.wtVal}>{weights[k]}</span>
          </label>
        ))}
        <div className={css.wtStack}>
          {priorities.map((k) => (
            <i key={k} style={{ background: colors[k], width: weights[k] + '%' }} />
          ))}
        </div>
        <div className={css.tuneSectLabel}>Budget target</div>
        <div className={css.tuneBudget}>
          <label htmlFor="week-budget">Weekly budget</label>
          <div className={css.moneyInput}>
            <span>{symbol(week.currency)}</span>
            <input
              onBlur={() => persist()}
              id="week-budget"
              aria-label={'Week budget (' + week.currency + ')'}
              type="number"
              min="0"
              step=".01"
              value={budget}
              placeholder="0"
              onChange={(e) => setBudget(e.target.value)}
            />
          </div>
        </div>
        <div className={css.tuneSectLabel}>Scope</div>
        <div className={css.scopeSeg}>
          <button
            type="button"
            aria-pressed={!todayOnly}
            className={!todayOnly ? css.on : ''}
            onClick={() => setTodayOnly(false)}
          >
            Whole week
          </button>
          <button
            type="button"
            disabled={!today}
            aria-pressed={todayOnly}
            className={todayOnly ? css.on : ''}
            onClick={() => setTodayOnly(true)}
          >
            Just today
          </button>
        </div>

        <ErrorMessage error={failure ?? error} />
        <button className={primary} type="submit" value="generate">
          <Icon name="spark" />
          Generate suggestions
        </button>
      </form>
    </PlannerDialog>
  );
}
