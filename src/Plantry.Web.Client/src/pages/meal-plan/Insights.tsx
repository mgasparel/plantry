import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import type { Week } from '../../api/slice8';
import { Icon, money } from './PlannerUI';
import css from './MealPlan.module.css';

export function Insights({ week, projected }: { week: Week; projected: boolean }) {
  const [narrow, setNarrow] = useState(
    () => window.matchMedia?.('(max-width: 1180px)').matches ?? false,
  );
  const [rail, setRail] = useState<boolean>();
  const collapse = useRef<HTMLButtonElement>(null);
  const reopen = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLElement>(null);
  const restoreFocus = useRef(false);
  function toggle(next: boolean) {
    restoreFocus.current = true;
    setRail(next);
  }
  useEffect(() => {
    const media = window.matchMedia?.('(max-width: 1180px)');
    function change() {
      restoreFocus.current =
        !!panel.current?.contains(document.activeElement) ||
        reopen.current === document.activeElement;
      setNarrow(media.matches);
      setRail(undefined);
    }
    media?.addEventListener('change', change);
    return () => media?.removeEventListener('change', change);
  }, []);
  const past = week.isHistoricalWeek;
  const title = past ? 'Past week' : 'Plan insights';
  const count = week.insights.length;
  const open = rail ?? !narrow;
  useLayoutEffect(() => {
    if (restoreFocus.current) {
      (open ? collapse : reopen).current?.focus({ preventScroll: true });
      restoreFocus.current = false;
    }
  }, [open]);
  return (
    <>
      <aside
        ref={panel}
        inert={!open}
        aria-hidden={!open}
        className={css.planRail}
        aria-label={title}
        onKeyDown={(e) => {
          if (e.key === 'Escape') toggle(false);
        }}
      >
        <div className={css.railHead}>
          <span className={css.riMark}>
            <Icon name="spark" />
          </span>
          <h3>{title}</h3>
          <span className={css.spacer} />
          {!past && count > 0 && <span className={css.riCount}>{count}</span>}
          <button
            ref={collapse}
            className={css.railCollapse}
            aria-label="Hide insights"
            onClick={() => toggle(false)}
          >
            <Icon name="right" />
          </button>
        </div>
        <div className={css.railScroll}>
          {!past && Number(week.pendingCount) > 0 && (
            <div className={css.callout} data-tone="preview">
              <span className={css.coIco}>
                <Icon name="spark" />
              </span>
              <div>
                <div className={css.coTitle}>
                  Previewing {week.pendingCount} suggestion
                  {Number(week.pendingCount) === 1 ? '' : 's'}
                </div>
                <div className={css.coBody}>
                  {projected
                    ? 'Your confirmed total — planned meals only — is '
                    : 'With suggestions accepted, your week would be '}
                  <b>
                    {projected
                      ? money(week.confirmedCost, week.currency, week.confirmedPartial)
                      : money(week.projectedCost, week.currency, week.projectedPartial)}
                  </b>{' '}
                  / wk. Tap the weekly cost at the top to switch.
                </div>
              </div>
            </div>
          )}
          {past || !count ? (
            <div className={css.railClean}>
              <div className={css.rcMark}>
                <Icon name={past ? 'clock' : 'accept'} />
              </div>
              <div className={css.rcT}>{past ? 'Past week' : 'No issues'}</div>
              <div className={css.rcS}>
                {past
                  ? 'Insights only apply to the current and upcoming weeks.'
                  : 'Nothing needs your attention.'}
              </div>
            </div>
          ) : (
            week.insights.map((item, i) => (
              <div key={i} className={css.callout} data-tone={item.tone}>
                <span className={css.coIco}>
                  <Icon
                    name={
                      item.icon === 'dollar-sign'
                        ? 'dollar'
                        : item.icon === 'calendar' ||
                            item.icon === 'clock' ||
                            item.icon === 'layers'
                          ? item.icon
                          : 'repeat'
                    }
                  />
                </span>
                <div>
                  <div className={css.coTitle}>{item.title}</div>
                  <div className={css.coBody}>{item.body}</div>
                  {item.actionUrl && (
                    <Link
                      className={css.coLink}
                      to={
                        item.actionUrl === '/Recipes?filter=use-soon'
                          ? '/recipes?soon=true'
                          : '/recipes'
                      }
                    >
                      View recipes
                    </Link>
                  )}
                </div>
              </div>
            ))
          )}
        </div>
        <Link className={css.defaults} to="/settings/meal-planning">
          Planning defaults
        </Link>
      </aside>
      {!open && (
        <button
          ref={reopen}
          className={css.railReopen}
          aria-label="Show insights"
          onClick={() => toggle(true)}
        >
          <Icon name="spark" />
          Insights{!past && count > 0 && <span className={css.rrBadge}>{count}</span>}
        </button>
      )}
    </>
  );
}
