import { useEffect, useState } from 'react';
import { ApiError } from '../../api/client';
import type { Schema } from '../../api/slice7';
import { uiStyles as ui } from '../../components/ui/Primitives';
import styles from './Recipes.module.css';

export const primary = ui.btn + ' ' + ui.btnPrimary;
export const secondary = ui.btn + ' ' + ui.btnSecondary;
export const ghost = ui.btn + ' ' + ui.btnGhost;
export const amount = (value: number) => String(Number(value.toFixed(4)));

export function useDebounced<T>(value: T, delay = 250) {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = window.setTimeout(() => setSettled(value), delay);
    return () => window.clearTimeout(timer);
  }, [value, delay]);
  return settled;
}

export function ErrorMessage({ error }: { error: Error | null }) {
  if (!error) return null;
  const parents = error instanceof ApiError ? error.problem?.includers : null;
  return (
    <div role="alert" className={ui.errorBanner}>
      {error.message} {Array.isArray(parents) && parents.join(', ')}
    </div>
  );
}

export function Options({ options }: { options: Schema['RecipeOption'][] }) {
  return options.map((o) => (
    <option key={o.id} value={o.id}>
      {o.name}
    </option>
  ));
}

export function RatingSummary({
  avg,
  rows,
}: {
  avg?: number | string | null;
  rows?: Schema['RecipeRatingBreakdownRow'][] | null;
}) {
  if (avg == null) return null;
  return (
    <details className={styles.rating}>
      <summary>★ {Number(avg).toFixed(1)} household</summary>
      {rows?.map((r) => (
        <div key={r.userId}>
          {r.isCurrentUser ? 'You' : r.displayName} · {r.stars ?? 'Unrated'}
        </div>
      ))}
    </details>
  );
}

export function price(value: number | string | null, currency: string) {
  return value === null
    ? '—'
    : new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(Number(value));
}

export function scaledAmount(value: number, fraction: boolean) {
  if (!fraction || value <= 0) return amount(value);
  const whole = Math.floor(value);
  const rest = value - whole;
  const glyphs: [number, string][] = [
    [0, ''],
    [1 / 8, '⅛'],
    [1 / 4, '¼'],
    [1 / 3, '⅓'],
    [3 / 8, '⅜'],
    [1 / 2, '½'],
    [5 / 8, '⅝'],
    [2 / 3, '⅔'],
    [3 / 4, '¾'],
    [7 / 8, '⅞'],
    [1, ''],
  ];
  const match = glyphs.find(([part]) => Math.abs(part - rest) <= 0.01);
  if (!match || (!whole && match[0] === 0)) return amount(value);
  return match[1] ? (whole ? String(whole) : '') + match[1] : String(whole + match[0]);
}
