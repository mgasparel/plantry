import { useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import type { Week } from '../../api/slice8';
import css from './MealPlan.module.css';

interface Props {
  children: (toggle: (() => void) | undefined) => ReactNode;
  days: Week['days'];
}

export function WeekCalendar({ children, days }: Props) {
  const [jump, setJump] = useState(false);
  const calendar = useRef<HTMLDivElement>(null);
  const [range, setRange] = useState<{ first: number; last: number } | null>(null);

  useLayoutEffect(() => {
    const viewport = calendar.current!;
    function measure() {
      if (viewport.scrollWidth <= viewport.clientWidth) {
        setRange(null);
        return;
      }
      // The grid shares equal tracks across all slots. Mark dates whose centres are visible.
      const width = viewport.scrollWidth / days.length;
      const first = Math.ceil(viewport.scrollLeft / width - 0.5);
      const last = Math.floor((viewport.scrollLeft + viewport.clientWidth) / width - 0.5);
      setRange((r) => (r?.first === first && r.last === last ? r : { first, last }));
    }
    measure();
    const observer = window.ResizeObserver && new ResizeObserver(measure);
    observer?.observe(viewport);
    observer?.observe(viewport.firstElementChild!);
    viewport.addEventListener('scroll', measure);
    return () => {
      observer?.disconnect();
      viewport.removeEventListener('scroll', measure);
    };
  }, [calendar, days.length]);

  return (
    <>
      {range && jump && (
        <nav className={css.dayNavigation} aria-label="Jump to day">
          {days.map((day, index) => (
            <button
              key={day.dateIso}
              type="button"
              aria-label={
                'Show ' +
                (day.isToday
                  ? 'Today ' + day.dateLabel + ', ' + day.dayName
                  : day.dayName + ' ' + day.dateLabel)
              }
              aria-current={day.isToday ? 'date' : undefined}
              aria-description={index >= range.first && index <= range.last ? 'In view' : undefined}
              onClick={() => {
                const viewport = calendar.current!;
                viewport.scrollLeft = (index * viewport.scrollWidth) / days.length;
              }}
            >
              {day.isToday ? 'Today' : day.dayName}
              <strong>{day.dateLabel}</strong>
            </button>
          ))}
        </nav>
      )}
      <div
        ref={calendar}
        className={css.calendar}
        role="region"
        aria-label="Weekly meals"
        tabIndex={0}
      >
        {children(range ? () => setJump(!jump) : undefined)}
      </div>
    </>
  );
}
