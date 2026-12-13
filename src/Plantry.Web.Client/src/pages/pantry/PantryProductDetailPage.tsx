import { useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { pantryApi, type PantryProductDetailResponse } from '../../api/slice3';
import { ApiError } from '../../api/client';
import {
  Badge,
  Card,
  PageHeader,
  uiStyles,
  type BadgeTone,
} from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';
import {
  AmendPurchaseSheet,
  ConsumeSheet,
  MoveLotSheet,
  PriceSheet,
  ProductAddStockSheet,
  ThresholdSheet,
} from './PantryProductDetailSheets';
import styles from './PantryPage.module.css';

function fmt(val: number | string): string {
  const n = Number(val);
  return Number.isNaN(n) ? String(val) : parseFloat(n.toFixed(3)).toString();
}

function expiryBadgeTone(tier?: string | null): BadgeTone {
  if (tier === 'urgent') return 'danger';
  if (tier === 'soon') return 'warning';
  return 'success';
}

export function PantryProductDetailPage() {
  const { id = '' } = useParams<{ id: string }>();
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [notice, setNotice] = useState<string | null>(null);
  const [consumeOpen, setConsumeOpen] = useState(false);
  const [consumeTargetEntryId, setConsumeTargetEntryId] = useState<string | null>(null);
  const [addStockOpen, setAddStockOpen] = useState(false);
  const [moveEntryId, setMoveEntryId] = useState<string | null>(null);
  const [thresholdOpen, setThresholdOpen] = useState(false);
  const [priceOpen, setPriceOpen] = useState(false);
  const [amendEntryId, setAmendEntryId] = useState<string | null>(null);

  const detailQuery = useQuery({
    queryKey: ['pantry', 'product', id],
    queryFn: () => pantryApi.getProductDetail(id),
    enabled: Boolean(id),
  });

  const needOptions = consumeOpen || addStockOpen || priceOpen;
  const optionsQuery = useQuery({
    queryKey: ['pantry', 'add-stock-options'],
    queryFn: () => pantryApi.getAddStockOptions(),
    enabled: needOptions,
  });

  const applyDetail = (updated: PantryProductDetailResponse) => {
    queryClient.setQueryData(['pantry', 'product', id], updated);
    void queryClient.invalidateQueries({ queryKey: ['pantry', 'list'] });
    void queryClient.invalidateQueries({ queryKey: ['today'] });
  };

  const openLotMutation = useMutation({
    mutationFn: ({ entryId, open }: { entryId: string; open: boolean }) =>
      open ? pantryApi.markLotOpened(id, entryId) : pantryApi.unmarkLotOpened(id, entryId),
    onSuccess: (res) => {
      applyDetail(res.detail);
      showToast(res.toast);
    },
    onError: (err) => showToast(err instanceof ApiError ? err.message : 'Action failed.', 'error'),
  });

  const discardLotMutation = useMutation({
    mutationFn: (entryId: string) => pantryApi.discardLot(id, entryId),
    onSuccess: (res) => {
      applyDetail(res.detail);
      showToast('Lot discarded.');
    },
    onError: (err) => showToast(err instanceof ApiError ? err.message : 'Could not discard lot.', 'error'),
  });

  if (detailQuery.isLoading) {
    return (
      <div className={uiStyles.page}>
        <Card>
          <p className={uiStyles.hint}>Loading product stock…</p>
        </Card>
      </div>
    );
  }

  const product = detailQuery.data;
  if (detailQuery.isError || !product) {
    return (
      <div className={uiStyles.page}>
        <PageHeader backTo="/pantry" backLabel="Pantry" title="Product not found" />
        <div className={uiStyles.errorBanner} role="alert">
          We couldn&apos;t load that product from your pantry.
        </div>
      </div>
    );
  }

  return (
    <div className={uiStyles.page} style={{ maxWidth: 1040 }}>
      <PageHeader
        backTo="/pantry"
        backLabel="Pantry"
        eyebrow={product.categoryName ?? 'Uncategorized'}
        title={product.name}
        actions={
          <>
            <Link
              to={`/catalog/products/${product.productId}`}
              className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
            >
              View in catalog →
            </Link>
            {!product.isParentProduct && (
              <>
                {product.lots.length > 0 ? (
                  <>
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
                      onClick={() => setAddStockOpen(true)}
                    >
                      Add stock
                    </button>
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
                      onClick={() => {
                        setConsumeTargetEntryId(null);
                        setConsumeOpen(true);
                      }}
                    >
                      Consume
                    </button>
                  </>
                ) : (
                  <button
                    type="button"
                    className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
                    onClick={() => setAddStockOpen(true)}
                  >
                    Add stock
                  </button>
                )}
              </>
            )}
          </>
        }
      />

      {/* 4-up Vitals Strip */}
      <div className={styles.vitalsGrid}>
        <div className={styles.vitalCard}>
          <span className={uiStyles.eyebrow}>On hand</span>
          <span
            className={`${styles.vitalValue} ${uiStyles.mono} ${
              product.isRunningLow ? styles.vitalValueWarn : ''
            }`}
          >
            {fmt(product.totalQuantity)} {product.displayUnitCode}
          </span>
          <span className={uiStyles.hint}>
            {product.isRunningLow
              ? 'Running low'
              : product.isParentProduct
                ? `Across ${product.variants.length} variant${product.variants.length === 1 ? '' : 's'}`
                : product.lots.length > 0
                  ? `Across ${product.lots.length} lot${product.lots.length === 1 ? '' : 's'}`
                  : 'None / not in stock'}
          </span>
          {product.unconvertedVariantIds.length > 0 && (
            <span className={uiStyles.hint}>
              + {product.unconvertedVariantIds.length} variant
              {product.unconvertedVariantIds.length === 1 ? '' : 's'} in other units
            </span>
          )}
        </div>

        <div className={styles.vitalCard}>
          <span className={uiStyles.eyebrow}>Next expiry</span>
          {product.nextExpiry ? (
            <>
              <div>
                {product.nextExpiry.label ? (
                  <Badge tone={expiryBadgeTone(product.nextExpiry.tier)}>
                    {product.nextExpiry.label}
                  </Badge>
                ) : (
                  <span className={styles.vitalValue}>{product.nextExpiry.shortDate}</span>
                )}
              </div>
              <span className={uiStyles.hint}>
                {product.nextExpiry.label ? `${product.nextExpiry.shortDate} · ` : ''}
                {product.nextExpiry.locationName ?? 'No location'}
              </span>
            </>
          ) : (
            <span className={styles.vitalValue}>—</span>
          )}
        </div>

        <div className={styles.vitalCard}>
          <span className={uiStyles.eyebrow}>Price</span>
          <span className={styles.vitalValue} style={{ fontSize: '1rem' }}>
            {product.price.displayText}
          </span>
          {product.price.canEdit ? (
            <button
              type="button"
              className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
              style={{ alignSelf: 'flex-start', paddingLeft: 0 }}
              onClick={() => setPriceOpen(true)}
            >
              {product.price.hasPrice ? 'Update ›' : 'Set price ›'}
            </button>
          ) : (
            <span className={uiStyles.hint}>{product.price.disabledReason}</span>
          )}
        </div>

        <div className={styles.vitalCard}>
          <span className={uiStyles.eyebrow}>Low-stock alert</span>
          <span className={styles.vitalValue} style={{ fontSize: '1rem' }}>
            {product.lowStockThreshold != null
              ? `Below ${fmt(product.lowStockThreshold)} ${product.displayUnitCode}`
              : '—'}
          </span>
          <button
            type="button"
            className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
            style={{ alignSelf: 'flex-start', paddingLeft: 0 }}
            onClick={() => setThresholdOpen(true)}
          >
            {product.lowStockThreshold != null ? 'Change ›' : 'Set alert ›'}
          </button>
        </div>
      </div>

      {/* Stats Strip (omitted when null) */}
      {product.stats && (
        <div className={styles.statsBar}>
          {product.stats.sparklinePoints && (
            <div style={{ display: 'inline-flex', alignItems: 'center', gap: 10 }}>
              <svg
                width={90}
                height={22}
                viewBox="0 0 90 22"
                className={styles.sparkline}
                aria-label="Price trend sparkline"
              >
                <polyline
                  fill="none"
                  stroke="var(--color-accent)"
                  strokeWidth={1.75}
                  points={product.stats.sparklinePoints}
                />
              </svg>
              {product.stats.medianFormatted && product.stats.medianUnitCode && (
                <Badge tone="neutral">
                  You pay {product.stats.medianFormatted}/{product.stats.medianUnitCode} median
                </Badge>
              )}
            </div>
          )}

          {product.stats.daysOfSupply != null && (
            <Badge tone="info">
              ~{Math.round(Number(product.stats.daysOfSupply))} day
              {Math.round(Number(product.stats.daysOfSupply)) === 1 ? '' : 's'} of supply left
            </Badge>
          )}

          {product.stats.wasteRate != null && (
            <Badge tone={Number(product.stats.wasteRate) > 0 ? 'danger' : 'success'}>
              Waste rate {Math.round(Number(product.stats.wasteRate) * 100)}%
            </Badge>
          )}
        </div>
      )}

      {notice && (
        <div className={styles.warningBanner} role="status">
          {notice}
        </div>
      )}

      {/* Parent View: Variants Breakdown */}
      {product.isParentProduct ? (
        <Card
          title="Variants"
          subtitle="Stock is tracked on individual variants. Select a variant to add or consume stock."
          badge={<Badge>{product.variants.length}</Badge>}
          flush
        >
          {product.variants.length === 0 ? (
            <div className={uiStyles.emptyState}>
              <p>No active variants yet.</p>
            </div>
          ) : (
            <ul className={uiStyles.rowList}>
              {product.variants.map((v) => (
                <li key={v.variantId} className={uiStyles.rowItem}>
                  <div className={uiStyles.rowMain}>
                    <Link to={`/pantry/products/${v.variantId}`} className={uiStyles.rowPrimary}>
                      {v.name} →
                    </Link>
                    <span className={`${uiStyles.rowSecondary} ${uiStyles.mono}`}>
                      {fmt(v.onHand)} {v.unitCode}
                      {v.convertedOnHand != null && v.unitCode !== product.displayUnitCode
                        ? ` (${fmt(v.convertedOnHand)} ${product.displayUnitCode})`
                        : ''}
                    </span>
                  </div>
                  <div className={uiStyles.rowTrailing}>
                    {Number(v.onHand) <= 0 ? (
                      <Badge tone="danger">Out</Badge>
                    ) : v.isLow ? (
                      <Badge tone="warning">Low</Badge>
                    ) : null}
                  </div>
                </li>
              ))}
            </ul>
          )}
        </Card>
      ) : (
        <>
          {/* Leaf View: On the shelf */}
          <Card
            title="On the shelf"
            badge={<Badge>{product.lots.length} lot{product.lots.length === 1 ? '' : 's'}</Badge>}
            flush
          >
            {product.lots.length === 0 ? (
              <div className={uiStyles.emptyState}>
                <p>No stock currently on hand.</p>
                <button
                  type="button"
                  className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                  onClick={() => setAddStockOpen(true)}
                >
                  Add stock
                </button>
              </div>
            ) : (
              <ul className={uiStyles.rowList}>
                {product.lots.map((lot) => (
                  <li key={lot.entryId} className={uiStyles.rowItem}>
                    <div className={uiStyles.rowMain}>
                      <div className={uiStyles.rowPrimary}>
                        <span className={uiStyles.mono}>
                          {fmt(lot.quantity)} {lot.unitCode}
                        </span>
                        <span>· {lot.locationName ?? 'No location'}</span>
                        {lot.isOpen && <Badge tone="info">Open</Badge>}
                        {lot.expiryLabel ? (
                          <Badge tone={expiryBadgeTone(lot.expiryTier)}>{lot.expiryLabel}</Badge>
                        ) : lot.shortExpiryDate ? (
                          <span className={uiStyles.hint}>Exp {lot.shortExpiryDate}</span>
                        ) : null}
                      </div>
                      {lot.purchasedShortDate && (
                        <span className={uiStyles.rowSecondary}>
                          Purchased {lot.purchasedShortDate}
                        </span>
                      )}
                    </div>

                    <div className={uiStyles.rowTrailing}>
                      <button
                        type="button"
                        className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                        onClick={() => {
                          setConsumeTargetEntryId(lot.entryId);
                          setConsumeOpen(true);
                        }}
                      >
                        Use
                      </button>
                      <button
                        type="button"
                        className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                        onClick={() => setMoveEntryId(lot.entryId)}
                      >
                        Move
                      </button>
                      <button
                        type="button"
                        className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                        disabled={openLotMutation.isPending}
                        onClick={() =>
                          openLotMutation.mutate({ entryId: lot.entryId, open: !lot.isOpen })
                        }
                      >
                        {lot.isOpen ? 'Unmark opened' : 'Mark opened'}
                      </button>
                      <button
                        type="button"
                        className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                        disabled={discardLotMutation.isPending}
                        onClick={() => {
                          if (window.confirm('Discard this entire lot?')) {
                            discardLotMutation.mutate(lot.entryId);
                          }
                        }}
                      >
                        Discard
                      </button>
                    </div>
                  </li>
                ))}
              </ul>
            )}
          </Card>

          {/* History */}
          <Card title="History" badge={<Badge>{product.history.length}</Badge>} flush>
            {product.history.length === 0 ? (
              <div className={uiStyles.cardBody}>
                <p className={uiStyles.hint}>No stock movements recorded yet.</p>
              </div>
            ) : (
              <div className={styles.tableWrap}>
                <table className={styles.table}>
                  <thead>
                    <tr>
                      <th>When</th>
                      <th>Change</th>
                      <th>Reason</th>
                      <th>Source</th>
                      <th className={styles.alignEnd}>Action</th>
                    </tr>
                  </thead>
                  <tbody>
                    {product.history.map((row) => {
                      const delta = Number(row.delta);
                      return (
                        <tr key={row.journalId}>
                          <td className={uiStyles.hint}>{row.whenLocal}</td>
                          <td
                            className={`${uiStyles.mono} ${
                              delta >= 0 ? styles.deltaPos : styles.deltaNeg
                            }`}
                          >
                            {delta >= 0 ? '+' : ''}
                            {fmt(delta)} {row.unitCode}
                          </td>
                          <td>{row.reason}</td>
                          <td>
                            {row.provenance ? (
                              <a
                                href={
                                  row.provenance.kind === 'Intake'
                                    ? `/Intake/Session/${row.provenance.targetId}${
                                        row.provenance.lineAnchorId
                                          ? `#line-${row.provenance.lineAnchorId}`
                                          : ''
                                      }`
                                    : `/Recipes/Details/${row.provenance.targetId}`
                                }
                              >
                                {row.provenance.kind === 'Cook' ? '🍲 ' : '🧾 '}
                                {row.provenance.label}
                              </a>
                            ) : (
                              <span className={uiStyles.hint}>{row.sourceType ?? '—'}</span>
                            )}
                          </td>
                          <td className={styles.alignEnd}>
                            {row.canAmend && (
                              <button
                                type="button"
                                className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                                onClick={() => setAmendEntryId(row.stockEntryId)}
                              >
                                Amend
                              </button>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            )}
          </Card>
        </>
      )}

      {/* Recipes */}
      <Card title="Recipes" badge={<Badge>{product.recipes.length}</Badge>} flush>
        {product.recipes.length === 0 ? (
          <div className={uiStyles.cardBody}>
            <p className={uiStyles.hint}>Not used in any recipes yet.</p>
          </div>
        ) : (
          <ul className={uiStyles.rowList}>
            {product.recipes.map((r) => (
              <li key={r.recipeId} className={uiStyles.rowItem}>
                <a href={`/Recipes/Details/${r.recipeId}`} className={uiStyles.rowPrimary}>
                  {r.name} →
                </a>
                <Badge tone={r.isProducer && !r.isConsumer ? 'success' : 'info'}>
                  {r.isConsumer && r.isProducer
                    ? 'Used in · Made by'
                    : r.isProducer
                      ? 'Made by'
                      : 'Used in'}
                </Badge>
              </li>
            ))}
          </ul>
        )}
      </Card>

      {/* 6 Sheets */}
      <ConsumeSheet
        open={consumeOpen}
        product={product}
        targetEntryId={consumeTargetEntryId}
        options={optionsQuery.data}
        onClose={() => setConsumeOpen(false)}
        onSuccess={(updated, nextNotice) => {
          applyDetail(updated);
          setNotice(nextNotice);
          showToast('Stock updated.');
        }}
      />

      <ProductAddStockSheet
        open={addStockOpen}
        product={product}
        options={optionsQuery.data}
        onClose={() => setAddStockOpen(false)}
        onSuccess={(updated) => {
          applyDetail(updated);
          showToast('Stock added.');
        }}
      />

      <MoveLotSheet
        productId={product.productId}
        entryId={moveEntryId}
        onClose={() => setMoveEntryId(null)}
        onSuccess={(updated) => {
          applyDetail(updated);
          showToast('Lot moved.');
        }}
      />

      <ThresholdSheet
        open={thresholdOpen}
        product={product}
        onClose={() => setThresholdOpen(false)}
        onSuccess={(updated) => {
          applyDetail(updated);
          showToast('Low-stock alert saved.');
        }}
      />

      <PriceSheet
        open={priceOpen}
        product={product}
        options={optionsQuery.data}
        onClose={() => setPriceOpen(false)}
        onSuccess={(updated) => {
          applyDetail(updated);
          showToast('Price saved.');
        }}
      />

      <AmendPurchaseSheet
        productId={product.productId}
        entryId={amendEntryId}
        onClose={() => setAmendEntryId(null)}
        onSuccess={(updated, toast) => {
          applyDetail(updated);
          showToast(toast);
        }}
      />
    </div>
  );
}
