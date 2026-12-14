import { Link } from 'react-router-dom';
import type { components } from '../../api/schema';
import { money } from './IntakeCommon';
import { UploadIcon } from './UploadIcon';
import styles from './IntakeUpload.module.css';

type Overview = components['schemas']['IntakeOverviewResponse'];

// Compare local calendar days, even across daylight-saving transitions.
function dayNumber(date: Date) {
  return Date.UTC(date.getFullYear(), date.getMonth(), date.getDate()) / 86400000;
}

function when({ createdAt, status }: Overview['recentIntakes'][number]) {
  const date = new Date(createdAt);
  const days = dayNumber(new Date()) - dayNumber(date);
  const short = date.toLocaleDateString('en-US', { month: 'short', day: 'numeric' });
  const label =
    days === 0
      ? 'Today'
      : days === 1
        ? 'Yesterday'
        : days < 7
          ? date.toLocaleDateString('en-US', { weekday: 'short' }) + ' ' + short
          : short + ', ' + date.getFullYear();
  return (
    label + (status === 'Ready' ? ' · being reviewed' : status === 'Failed' ? ' · failed' : '')
  );
}

function RecentIntakes({ data }: { data: Overview }) {
  return (
    <section className={styles.panel}>
      <div className={styles.panelHead}>
        <h2>Recent intakes</h2>
        <Link className={styles.link} to="/intake/history">
          View all →
        </Link>
      </div>
      {!data.recentIntakes.length && (
        <div className={styles.empty}>
          <div className={styles.emptyTitle}>No receipts yet</div>
          <div className={styles.emptyBody}>Upload your first one above.</div>
        </div>
      )}
      {data.recentIntakes.map((row) => {
        const store = row.store || 'Unknown store';
        return (
          <div key={row.id} className={styles.recentRow}>
            <div className={styles.recentIco}>
              <UploadIcon name="receipt" />
            </div>
            <div className={styles.recentMain}>
              {row.status === 'Committed' ? (
                <Link className={styles.recentTitle} to={'/intake/session/' + row.id}>
                  {store}
                </Link>
              ) : (
                <div className={styles.recentTitle}>{store}</div>
              )}
              <div className={styles.recentSub}>{when(row)}</div>
            </div>
            {row.status === 'Ready' ? (
              <Link className={styles.resume} to={'/intake/review/' + row.id}>
                Resume
              </Link>
            ) : (
              <div className={styles.recentAmt}>{money(row.amount, data.currencySymbol)}</div>
            )}
          </div>
        );
      })}
    </section>
  );
}

export function UploadPanels({ data }: { data: Overview }) {
  const stats = [
    ['Groceries logged', money(data.groceriesTotal, data.currencySymbol)],
    ['Receipts scanned', data.receiptsScanned],
    ['Items in pantry', data.itemsInPantry],
    ['Expiring soon', data.expiringSoonCount],
  ] as const;
  return (
    <div className={styles.columns}>
      <RecentIntakes data={data} />
      <section className={styles.panel}>
        <h2>This month</h2>
        <div className={styles.statGrid}>
          {stats.map(([label, value]) => (
            <div key={label}>
              <div className={styles.statNum}>{value}</div>
              <div className={styles.statLbl}>{label}</div>
            </div>
          ))}
        </div>
        <div className={styles.statFooter}>
          <UploadIcon name="clock" />
          Average review time this month: <strong>{data.averageReviewTimeDisplay}</strong>
        </div>
      </section>
    </div>
  );
}
