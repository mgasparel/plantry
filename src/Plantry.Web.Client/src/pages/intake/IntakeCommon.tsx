import { Navigate } from 'react-router-dom';
import { ApiError } from '../../api/client';
import { uiStyles } from '../../components/ui/Primitives';
import styles from './Intake.module.css';

export const primary = uiStyles.btn + ' ' + uiStyles.btnPrimary;
export const secondary = uiStyles.btn + ' ' + uiStyles.btnSecondary;
export const ghost = uiStyles.btn + ' ' + uiStyles.btnGhost;
export const money = (value: number | string | null, symbol: string) =>
  value == null ? '—' : symbol + Number(value).toFixed(2);
export const dateLabel = (date: string) =>
  new Date(date + 'T12:00:00').toLocaleDateString(undefined, {
    year: 'numeric',
    month: 'short',
    day: 'numeric',
  });

export function LoadState({ error, sessionId }: { error: Error | null; sessionId?: string }) {
  if (!error) return <p role="status">Loading…</p>;
  if (sessionId && error instanceof ApiError && error.status === 409) {
    const status = error.problem?.sessionStatus;
    if (status === 'Ready') return <Navigate replace to={'/intake/review/' + sessionId} />;
    if (status === 'Committed') return <Navigate replace to={'/intake/session/' + sessionId} />;
    return <Navigate replace to="/intake/history" />;
  }
  return <Alert error={error} />;
}

export function Alert({ error }: { error: Error | null }) {
  if (!error) return null;
  return (
    <div role="alert" className={uiStyles.errorBanner}>
      {error.message}
    </div>
  );
}

export function Metrics({ items }: { items: [string, React.ReactNode][] }) {
  return (
    <dl className={styles.metrics}>
      {items.map(([label, value]) => (
        <div key={label}>
          <dt>{label}</dt>
          <dd>{value}</dd>
        </div>
      ))}
    </dl>
  );
}
