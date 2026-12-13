import { useEffect, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { dealsApi } from '../../api/slice4';
import { Badge, Card, PageHeader, SegmentedControl, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';
import styles from './DealsPage.module.css';

function formatShortDate(isoDate: string): string {
  const parts = isoDate.split('-').map(Number);
  if (parts.length !== 3 || parts.some((n) => Number.isNaN(n))) return isoDate;
  const date = new Date(Date.UTC(parts[0]!, parts[1]! - 1, parts[2]!));
  return date.toLocaleDateString('en-GB', { day: 'numeric', month: 'short', timeZone: 'UTC' });
}

export function DealsPage() {
  const location = useLocation();
  const queryClient = useQueryClient();
  const { showToast } = useToast();
  const [groupBy, setGroupBy] = useState<'store' | 'category'>('store');
  const [addedDealIds, setAddedDealIds] = useState<Record<string, boolean>>({});
  const [highlightedId, setHighlightedId] = useState<string | null>(null);

  const boardQuery = useQuery({
    queryKey: ['deals'],
    queryFn: () => dealsApi.getBoard(),
  });

  const addMutation = useMutation({
    mutationFn: ({ dealId, productId }: { dealId: string; productId: string }) =>
      dealsApi.addToShopping(dealId, productId),
    onSuccess: async (_data, vars) => {
      setAddedDealIds((prev) => ({ ...prev, [vars.dealId]: true }));
      await queryClient.invalidateQueries({ queryKey: ['shopping'] });
      showToast('Added to shopping list');
    },
  });

  const data = boardQuery.data;

  useEffect(() => {
    if (!location.hash.startsWith('#deal-') || !data) return;
    const targetId = location.hash.slice(1);
    const el = document.getElementById(targetId);
    if (el) {
      el.scrollIntoView({ behavior: 'smooth', block: 'center' });
      setHighlightedId(targetId);
    }
  }, [location.hash, data, groupBy]);

  const groups = data ? (groupBy === 'store' ? data.groupedByStore : data.groupedByCategory) : [];

  return (
    <div className={uiStyles.page}>
      <PageHeader
        title="Deals"
        subtitle="Active weekly flyer deals matched to your household catalog."
        actions={
          <Link to="/settings/stores-and-deals" className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}>
            Manage stores
          </Link>
        }
      />

      {boardQuery.isError && (
        <div className={uiStyles.alertDanger} role="alert">
          Could not load deals right now.
        </div>
      )}

      {data && data.isEmpty && (
        <Card>
          <div className={uiStyles.emptyState}>
            <p className={uiStyles.emptyStateTitle}>No deals yet</p>
            <p className={uiStyles.emptyStateDesc}>
              Subscribe to a local store flyer to see weekly deals and stock-up alerts matched to your pantry.
            </p>
            <Link to="/settings/stores-and-deals" className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}>
              Subscribe to a store
            </Link>
          </div>
        </Card>
      )}

      {data && !data.isEmpty && (
        <>
          {data.alerts.length > 0 && (
            <Card title="Stock up" badge={<Badge tone="success">{data.alerts.length}</Badge>} flush>
              <ul className={uiStyles.rowList}>
                {data.alerts.map((alert) => {
                  const isAdded = Boolean(addedDealIds[alert.dealId]);
                  return (
                    <li key={alert.dealId} className={uiStyles.rowItem}>
                      <div className={uiStyles.rowMain}>
                        <div className={uiStyles.rowPrimary}>
                          <Link to={`/pantry/products/${alert.productId}`}>{alert.productName}</Link>
                          <Badge tone="success">Deal</Badge>
                        </div>
                        <div className={uiStyles.rowSecondary}>
                          {alert.storeName} · {alert.formattedPrice} · valid until {formatShortDate(alert.validTo)}
                        </div>
                      </div>
                      <div className={uiStyles.rowTrailing}>
                        <button
                          type="button"
                          className={`${uiStyles.btn} ${isAdded ? uiStyles.btnSecondary : uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                          disabled={isAdded || addMutation.isPending}
                          onClick={() => addMutation.mutate({ dealId: alert.dealId, productId: alert.productId })}
                        >
                          {isAdded ? 'Added' : 'Add to list'}
                        </button>
                      </div>
                    </li>
                  );
                })}
              </ul>
            </Card>
          )}

          {Number(data.pendingCount) > 0 && (
            <div className={styles.bannerCard}>
              <div className={uiStyles.rowMain}>
                <div className={uiStyles.rowPrimary}>
                  <Badge tone="warning">{Number(data.pendingCount)} to review</Badge>
                  <span>New deals need a quick look</span>
                </div>
                <span className={uiStyles.rowSecondary}>
                  Confirm sure matches, judge close calls, or dismiss clutter in a guided pass.
                </span>
              </div>
              <Link to="/deals/review" className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}>
                Review deals
              </Link>
            </div>
          )}

          <Card
            title="Active deals"
            badge={<Badge>{data.activeDeals.length}</Badge>}
            headerActions={
              <SegmentedControl
                ariaLabel="Group active deals"
                value={groupBy}
                onChange={setGroupBy}
                options={[
                  { value: 'store', label: 'By store' },
                  { value: 'category', label: 'By category' },
                ]}
              />
            }
            flush
          >
            {groups.length === 0 ? (
              <div className={uiStyles.cardBody}>
                <div className={uiStyles.emptyState}>
                  <p className={uiStyles.emptyStateTitle}>No active deals right now</p>
                  <p className={uiStyles.emptyStateDesc}>
                    {Number(data.pendingCount) > 0
                      ? 'Review your pending deals above to promote matched specials into your active list.'
                      : 'Check back when the next weekly flyer arrives.'}
                  </p>
                </div>
              </div>
            ) : (
              <div>
                {groups.map((group) => (
                  <div key={group.label}>
                    <div
                      style={{
                        padding: '0.6rem 1.25rem',
                        background: 'var(--color-surface-2)',
                        borderBottom: '1px solid var(--color-border-subtle)',
                        fontSize: 'var(--font-size-xs)',
                        fontWeight: 700,
                        textTransform: 'uppercase',
                        letterSpacing: '0.05em',
                        color: 'var(--color-text-muted)',
                      }}
                    >
                      {group.label} ({group.deals.length})
                    </div>
                    <ul className={uiStyles.rowList}>
                      {group.deals.map((deal) => {
                        const domId = `deal-${deal.dealId}`;
                        return (
                          <li
                            key={deal.dealId}
                            id={domId}
                            className={`${uiStyles.rowItem} ${highlightedId === domId ? styles.dealRowHighlighted : ''}`}
                          >
                            <div className={uiStyles.rowMain}>
                              <div className={uiStyles.rowPrimary}>
                                {deal.productId ? (
                                  <Link to={`/pantry/products/${deal.productId}`}>{deal.displayName}</Link>
                                ) : (
                                  <span>{deal.displayName}</span>
                                )}
                                {deal.autoMatched && <Badge tone="info">Auto-matched</Badge>}
                              </div>
                              <div className={uiStyles.rowSecondary}>
                                {deal.storeName}
                                {deal.saleStory ? ` · ${deal.saleStory}` : ''}
                                {` · Valid until ${formatShortDate(deal.validTo)}`}
                              </div>
                            </div>
                            <div className={uiStyles.rowTrailing}>
                              <span className={styles.priceMain}>{deal.formattedPrice}</span>
                              {deal.autoMatched && (
                                <Link
                                  to={`/deals/review?dealId=${encodeURIComponent(deal.dealId)}`}
                                  className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                                >
                                  Correct match
                                </Link>
                              )}
                            </div>
                          </li>
                        );
                      })}
                    </ul>
                  </div>
                ))}
              </div>
            )}
          </Card>
        </>
      )}
    </div>
  );
}
