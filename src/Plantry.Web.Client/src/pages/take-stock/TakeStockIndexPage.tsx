import { Link } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { takeStockApi } from '../../api/slice5';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import styles from './TakeStockPage.module.css';

export function TakeStockIndexPage() {
  const query = useQuery({
    queryKey: ['take-stock', 'locations'],
    queryFn: () => takeStockApi.getLocations(),
  });

  const data = query.data;

  return (
    <div className={uiStyles.page}>
      <PageHeader
        eyebrow="Take Stock"
        title="Walk your kitchen"
        subtitle="Pick a storage spot to check off what you see and keep pantry records honest."
      />

      {query.isError && (
        <div className={uiStyles.alertDanger} role="alert">
          Could not load storage locations.
        </div>
      )}

      {data && data.locations.length === 0 && (
        <Card>
          <div className={uiStyles.emptyState}>
            <p className={uiStyles.emptyStateTitle}>No storage locations yet</p>
            <p className={uiStyles.emptyStateDesc}>
              Create at least one location (like Fridge, Freezer, or Pantry) to start taking stock.
            </p>
            <Link to="/catalog/locations" className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}>
              Create a location
            </Link>
          </div>
        </Card>
      )}

      {data && data.locations.length > 0 && (
        <div className={styles.locationGrid}>
          {data.locations.map((loc) => (
            <Link
              key={loc.locationId}
              to={`/pantry/take-stock/walk/${loc.locationId}`}
              className={styles.locationCard}
            >
              <span className={styles.locationName}>{loc.locationName}</span>
              <span className={styles.locationFreshness}>{loc.countedAgo}</span>
            </Link>
          ))}

          {Number(data.noLocationCount) > 0 && (
            <Link
              to="/pantry/take-stock/no-location"
              className={`${styles.locationCard} ${styles.locationCardWarn}`}
            >
              <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 8 }}>
                <span className={styles.locationName}>No location</span>
                <Badge tone="warning">{Number(data.noLocationCount)}</Badge>
              </div>
              <span className={styles.locationFreshness}>Tracked products that still need filing</span>
            </Link>
          )}
        </div>
      )}
    </div>
  );
}
