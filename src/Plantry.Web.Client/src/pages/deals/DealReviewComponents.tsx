import { useEffect, useMemo, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { dealsApi, type DealReviewItemDto, type DealReviewResponse } from '../../api/slice4';
import { Badge, SegmentedControl, Sheet, uiStyles } from '../../components/ui/Primitives';
import {
  DECK_SWIPE_THRESHOLD,
  applyBack,
  applySkip,
  buildDeckOrder,
  cardTransform,
  deckProgress,
  nextBaseline,
  reconcileSkipStack,
  stampOpacity,
  swipeVerb,
} from './dealDeckLogic';
import styles from './DealsPage.module.css';

export function UnitMismatchHint({ hint }: { hint: string | null | undefined }) {
  const [open, setOpen] = useState(false);
  const wrapRef = useRef<HTMLSpanElement>(null);

  useEffect(() => {
    if (!open) return;
    function onDocClick(e: MouseEvent) {
      if (wrapRef.current && !wrapRef.current.contains(e.target as Node)) setOpen(false);
    }
    function onKey(e: KeyboardEvent) {
      if (e.key === 'Escape') setOpen(false);
    }
    document.addEventListener('mousedown', onDocClick);
    window.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('mousedown', onDocClick);
      window.removeEventListener('keydown', onKey);
    };
  }, [open]);

  if (!hint) return null;

  return (
    <span
      ref={wrapRef}
      className={styles.hintWrap}
      onMouseEnter={() => setOpen(true)}
      onMouseLeave={() => setOpen(false)}
    >
      <button
        type="button"
        className={styles.hintBtn}
        aria-expanded={open}
        onClick={(e) => {
          e.stopPropagation();
          setOpen((v) => !v);
        }}
      >
        Unit differs
      </button>
      {open && (
        <span className={styles.hintPopover} role="tooltip" onClick={(e) => e.stopPropagation()}>
          {hint}
        </span>
      )}
    </span>
  );
}

export function PurchaseContextChips({ item }: { item: DealReviewItemDto }) {
  const p = item.purchase;
  if (!p) return null;

  const delta = p.percentDelta !== null && p.percentDelta !== undefined ? Number(p.percentDelta) : null;

  return (
    <div className={styles.purchaseChips}>
      <span className={styles.purchaseChip}>
        You pay <strong>{p.formattedAverageUnitPrice}</strong>
        {p.averagePriceBasis} avg
      </span>
      {delta !== null ? (
        <span
          className={`${styles.purchaseChip} ${delta <= 0 ? styles.purchaseDeltaGood : styles.purchaseDeltaHigh}`}
        >
          {delta <= 0 ? `${Math.abs(delta).toFixed(0)}% below avg` : `${delta.toFixed(0)}% above avg`}
        </span>
      ) : (
        p.priceComparisonNote && <span className={styles.purchaseChip}>{p.priceComparisonNote}</span>
      )}
      {p.averagePurchaseIntervalLabel && (
        <span className={styles.purchaseChip}>Bought every ~{p.averagePurchaseIntervalLabel}</span>
      )}
      <span className={styles.purchaseChip}>Last bought {p.lastPurchasedAt}</span>
    </div>
  );
}

export function DealReviewCard({
  item,
  busy,
  onConfirm,
  onCorrect,
  onReject,
}: {
  item: DealReviewItemDto;
  busy: boolean;
  onConfirm: (deal: DealReviewItemDto) => void;
  onCorrect: (deal: DealReviewItemDto) => void;
  onReject: (deal: DealReviewItemDto) => void;
}) {
  const canConfirm = item.hasSuggestion && !item.isAlreadyConfirmed && !item.isNoise;

  return (
    <li className={uiStyles.rowItem}>
      <div className={uiStyles.rowMain} style={{ gap: 6 }}>
        <div className={uiStyles.rowPrimary}>
          <span title={item.rawName}>{item.displayName}</span>
          {item.brand && <Badge>{item.brand}</Badge>}
          {item.isNoise && <Badge tone="warning">No usable price</Badge>}
          {item.isAlreadyConfirmed && <Badge tone="info">Confirmed</Badge>}
        </div>

        <div className={uiStyles.rowSecondary}>
          <span className={styles.priceMain}>{item.formattedPrice}</span>
          {item.priceBasis && <span className={styles.priceBasis}> {item.priceBasis}</span>}
          {item.saleStory && ` · ${item.saleStory}`}
        </div>

        {item.hasSuggestion && item.suggestedProductName && (
          <div className={uiStyles.rowSecondary} style={{ display: 'flex', flexWrap: 'wrap', gap: 6, alignItems: 'center' }}>
            <span>
              Suggested: <strong>{item.suggestedProductName}</strong>
            </span>
            {item.suggestedProductIsParent && <Badge>any variant</Badge>}
            {item.suggestedProductUnitCode && <span>· Stocked as {item.suggestedProductUnitCode}</span>}
            <UnitMismatchHint hint={item.unitMismatchHint} />
          </div>
        )}

        {item.reasoning && <div className={uiStyles.rowSecondary}>{item.reasoning}</div>}

        <PurchaseContextChips item={item} />
      </div>

      <div className={uiStyles.rowTrailing}>
        {canConfirm && (
          <button
            type="button"
            className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
            disabled={busy}
            onClick={() => onConfirm(item)}
          >
            Confirm
          </button>
        )}
        <button
          type="button"
          className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
          disabled={busy}
          onClick={() => onCorrect(item)}
        >
          {item.hasSuggestion ? 'Change match' : 'Match product'}
        </button>
        <button
          type="button"
          className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
          disabled={busy}
          onClick={() => onReject(item)}
        >
          Reject
        </button>
      </div>
    </li>
  );
}

function readSessionArray(key: string): string[] {
  try {
    const raw = window.sessionStorage.getItem(key);
    if (!raw) return [];
    const parsed: unknown = JSON.parse(raw);
    return Array.isArray(parsed) ? parsed.filter((x): x is string => typeof x === 'string') : [];
  } catch {
    return [];
  }
}

function writeSessionArray(key: string, values: string[]): void {
  try {
    window.sessionStorage.setItem(key, JSON.stringify(values));
  } catch {
    // ignore storage quota errors
  }
}

function readSessionNumber(key: string): number {
  try {
    const raw = window.sessionStorage.getItem(key);
    const n = raw ? Number(raw) : 0;
    return Number.isFinite(n) ? n : 0;
  } catch {
    return 0;
  }
}

function writeSessionNumber(key: string, val: number): void {
  try {
    window.sessionStorage.setItem(key, String(val));
  } catch {
    // ignore storage quota errors
  }
}

export function Step2SwipeDeck({
  flyerKey,
  deals,
  sheetOpen,
  busy,
  onConfirm,
  onCorrect,
  onReject,
}: {
  flyerKey: string;
  deals: DealReviewItemDto[];
  sheetOpen: boolean;
  busy: boolean;
  onConfirm: (deal: DealReviewItemDto) => void;
  onCorrect: (deal: DealReviewItemDto) => void;
  onReject: (deal: DealReviewItemDto) => void;
}) {
  const orderKey = `plantry.dealDeck.order.${flyerKey}`;
  const baseKey = `plantry.dealDeck.base.${flyerKey}`;
  const skipsKey = `plantry.dealDeck.skips.${flyerKey}`;

  const dealById = useMemo(() => new Map(deals.map((d) => [d.dealId, d])), [deals]);
  const eligibleIds = useMemo(() => deals.map((d) => d.dealId), [deals]);

  const [order, setOrder] = useState<string[]>(() => buildDeckOrder(eligibleIds, readSessionArray(orderKey)));
  const [skipStack, setSkipStack] = useState<string[]>(() =>
    reconcileSkipStack(readSessionArray(skipsKey), buildDeckOrder(eligibleIds, readSessionArray(orderKey))),
  );
  const [baseline, setBaseline] = useState<number>(() => nextBaseline(readSessionNumber(baseKey), eligibleIds.length));

  const [dragDx, setDragDx] = useState(0);
  const [dragging, setDragging] = useState(false);
  const dragStartX = useRef<number | null>(null);
  const activePointerId = useRef<number | null>(null);

  useEffect(() => {
    const priorOrder = readSessionArray(orderKey);
    const nextOrder = buildDeckOrder(eligibleIds, priorOrder);
    const nextSkips = reconcileSkipStack(readSessionArray(skipsKey), nextOrder);
    const nextBase = nextBaseline(readSessionNumber(baseKey), nextOrder.length);
    setOrder(nextOrder);
    setSkipStack(nextSkips);
    setBaseline(nextBase);
    writeSessionArray(orderKey, nextOrder);
    writeSessionArray(skipsKey, nextSkips);
    writeSessionNumber(baseKey, nextBase);
  }, [eligibleIds, orderKey, skipsKey, baseKey]);

  const currentId = order[0];
  const currentDeal = currentId ? dealById.get(currentId) : undefined;
  const canConfirm = Boolean(currentDeal?.hasSuggestion && !currentDeal.isNoise);

  function handleSkip() {
    const next = applySkip(order, skipStack);
    setOrder(next.order);
    setSkipStack(next.skipStack);
    writeSessionArray(orderKey, next.order);
    writeSessionArray(skipsKey, next.skipStack);
  }

  function handleUndoSkip() {
    const next = applyBack(order, skipStack);
    setOrder(next.order);
    setSkipStack(next.skipStack);
    writeSessionArray(orderKey, next.order);
    writeSessionArray(skipsKey, next.skipStack);
  }

  useEffect(() => {
    if (!currentDeal || sheetOpen || busy) return;

    function onKeyDown(e: KeyboardEvent) {
      if (e.metaKey || e.ctrlKey || e.altKey) return;
      const target = e.target as HTMLElement | null;
      if (
        target &&
        (target.tagName === 'INPUT' ||
          target.tagName === 'TEXTAREA' ||
          target.tagName === 'SELECT' ||
          target.tagName === 'BUTTON' ||
          target.tagName === 'A' ||
          target.isContentEditable)
      ) {
        return;
      }

      const key = e.key.toLowerCase();
      if ((e.key === 'Enter' || e.key === 'ArrowRight') && canConfirm && currentDeal) {
        e.preventDefault();
        onConfirm(currentDeal);
      } else if ((key === 'x' || e.key === 'ArrowLeft') && currentDeal) {
        e.preventDefault();
        onReject(currentDeal);
      } else if (key === 'm' && currentDeal) {
        e.preventDefault();
        onCorrect(currentDeal);
      } else if (key === 's') {
        e.preventDefault();
        handleSkip();
      } else if (key === 'z' && skipStack.length > 0) {
        e.preventDefault();
        handleUndoSkip();
      }
    }

    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [currentDeal, canConfirm, sheetOpen, busy, skipStack.length, order]);

  if (!currentDeal) return null;

  const prog = deckProgress(order.length, baseline);
  const opacity = stampOpacity(dragDx, DECK_SWIPE_THRESHOLD);

  function handlePointerDown(e: React.PointerEvent<HTMLDivElement>) {
    if (busy) return;
    const target = e.target as HTMLElement;
    if (target.closest('button, a')) return;
    dragStartX.current = e.clientX;
    activePointerId.current = e.pointerId;
    setDragging(true);
    e.currentTarget.setPointerCapture(e.pointerId);
  }

  function handlePointerMove(e: React.PointerEvent<HTMLDivElement>) {
    if (!dragging || activePointerId.current !== e.pointerId || dragStartX.current === null) return;
    setDragDx(e.clientX - dragStartX.current);
  }

  function handlePointerUp(e: React.PointerEvent<HTMLDivElement>) {
    if (!dragging || activePointerId.current !== e.pointerId) return;
    const dx = dragDx;
    setDragging(false);
    setDragDx(0);
    dragStartX.current = null;
    activePointerId.current = null;
    try {
      e.currentTarget.releasePointerCapture(e.pointerId);
    } catch {
      // ignore if already released
    }

    const verb = swipeVerb(dx, DECK_SWIPE_THRESHOLD);
    if (verb === 'confirm' && canConfirm && currentDeal) {
      onConfirm(currentDeal);
    } else if (verb === 'reject' && currentDeal) {
      onReject(currentDeal);
    }
  }

  return (
    <div className={styles.deckShell}>
      <div className={styles.progressBarWrap} style={{ width: '100%', maxWidth: 580 }}>
        <div className={styles.progressHeader}>
          <span>Judgement calls</span>
          <span>{prog.left} left</span>
        </div>
        <div className={styles.meterTrack}>
          <div className={styles.meterFill} style={{ width: `${prog.percent}%` }} />
        </div>
      </div>

      <div className={styles.deckCardStage}>
        <div
          className={`${styles.focusCard} ${dragging ? styles.focusCardDragging : ''}`}
          style={{ transform: dragDx !== 0 ? cardTransform(dragDx) : undefined }}
          onPointerDown={handlePointerDown}
          onPointerMove={handlePointerMove}
          onPointerUp={handlePointerUp}
          onPointerCancel={handlePointerUp}
        >
          {canConfirm && opacity.confirm > 0.05 && (
            <span
              className={`${styles.swipeStamp} ${styles.swipeStampConfirm}`}
              style={{ opacity: opacity.confirm }}
            >
              ✓ Confirm
            </span>
          )}
          {opacity.reject > 0.05 && (
            <span
              className={`${styles.swipeStamp} ${styles.swipeStampReject}`}
              style={{ opacity: opacity.reject }}
            >
              ✕ Reject
            </span>
          )}

          <div className={uiStyles.rowMain} style={{ gap: 8 }}>
            <div className={uiStyles.rowPrimary} style={{ fontSize: 'var(--font-size-lg)' }}>
              <span title={currentDeal.rawName}>{currentDeal.displayName}</span>
              {currentDeal.brand && <Badge>{currentDeal.brand}</Badge>}
              {currentDeal.isNoise && <Badge tone="warning">No usable price</Badge>}
            </div>
            <div>
              <span className={styles.priceMain} style={{ fontSize: 'var(--font-size-xl)' }}>
                {currentDeal.formattedPrice}
              </span>
              {currentDeal.priceBasis && <span className={styles.priceBasis}> {currentDeal.priceBasis}</span>}
              {currentDeal.saleStory && (
                <span className={uiStyles.rowSecondary}> · {currentDeal.saleStory}</span>
              )}
            </div>
          </div>

          {currentDeal.hasSuggestion && currentDeal.suggestedProductName ? (
            <div
              style={{
                padding: 'var(--space-3)',
                borderRadius: 'var(--radius-md)',
                background: 'var(--color-surface-2)',
                display: 'flex',
                flexDirection: 'column',
                gap: 6,
              }}
            >
              <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 8 }}>
                <span style={{ fontSize: 'var(--font-size-sm)' }}>
                  Suggested match: <strong>{currentDeal.suggestedProductName}</strong>
                </span>
                {currentDeal.suggestedProductIsParent && <Badge>any variant</Badge>}
                {currentDeal.suggestedProductUnitCode && (
                  <span className={uiStyles.rowSecondary}>Stocked as {currentDeal.suggestedProductUnitCode}</span>
                )}
                <UnitMismatchHint hint={currentDeal.unitMismatchHint} />
              </div>
              {currentDeal.reasoning && <span className={uiStyles.rowSecondary}>{currentDeal.reasoning}</span>}
            </div>
          ) : (
            <div className={uiStyles.rowSecondary}>No catalog match suggested yet.</div>
          )}

          <PurchaseContextChips item={currentDeal} />

          <div className={styles.deckActions}>
            <button
              type="button"
              className={`${uiStyles.btn} ${uiStyles.btnGhost}`}
              disabled={busy}
              onClick={() => onReject(currentDeal)}
            >
              Reject
            </button>
            <button
              type="button"
              className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
              disabled={busy}
              onClick={() => onCorrect(currentDeal)}
            >
              Change match
            </button>
            {canConfirm && (
              <button
                type="button"
                className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
                disabled={busy}
                onClick={() => onConfirm(currentDeal)}
              >
                Confirm
              </button>
            )}
          </div>
        </div>
      </div>

      <div className={styles.deckSecondaryActions}>
        <button
          type="button"
          className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
          disabled={skipStack.length === 0 || busy}
          onClick={handleUndoSkip}
        >
          ← Undo skip
        </button>
        <button
          type="button"
          className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
          disabled={order.length <= 1 || busy}
          onClick={handleSkip}
        >
          Skip for now →
        </button>
      </div>

      <div className={styles.kbdBar} aria-label="Keyboard shortcuts">
        <span>
          <kbd className={styles.kbd}>Enter</kbd> / <kbd className={styles.kbd}>→</kbd> Confirm
        </span>
        <span>
          <kbd className={styles.kbd}>X</kbd> / <kbd className={styles.kbd}>←</kbd> Reject
        </span>
        <span>
          <kbd className={styles.kbd}>M</kbd> Match
        </span>
        <span>
          <kbd className={styles.kbd}>S</kbd> Skip
        </span>
        <span>
          <kbd className={styles.kbd}>Z</kbd> Undo skip
        </span>
      </div>
    </div>
  );
}

export function CorrectDealSheet({
  deal,
  options,
  submitting,
  error,
  onClose,
  onSubmitExisting,
  onSubmitNew,
}: {
  deal: DealReviewItemDto | null;
  options: Pick<DealReviewResponse, 'unitOptions' | 'categoryOptions' | 'locationOptions'>;
  submitting: boolean;
  error: string | null;
  onClose: () => void;
  onSubmitExisting: (dealId: string, productId: string) => void;
  onSubmitNew: (
    dealId: string,
    payload: {
      name: string;
      unitId: string;
      categoryId: string | null;
      defaultLocationId: string | null;
    },
  ) => void;
}) {
  const [mode, setMode] = useState<'search' | 'create'>('search');
  const [searchText, setSearchText] = useState('');
  const [newName, setNewName] = useState('');
  const [newUnitId, setNewUnitId] = useState('');
  const [newCategoryId, setNewCategoryId] = useState('');
  const [newLocationId, setNewLocationId] = useState('');

  useEffect(() => {
    if (deal) {
      setMode('search');
      setSearchText(deal.displayName);
      setNewName(deal.displayName);
      setNewUnitId(options.unitOptions[0]?.id ?? '');
      setNewCategoryId('');
      setNewLocationId('');
    }
  }, [deal, options.unitOptions]);

  const searchQuery = useQuery({
    queryKey: ['deals', 'review', 'product-search', searchText],
    queryFn: () => dealsApi.searchReviewProducts(searchText),
    enabled: Boolean(deal) && mode === 'search' && searchText.trim().length > 0,
  });

  function handleCreateSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (!deal || !newName.trim() || !newUnitId) return;
    onSubmitNew(deal.dealId, {
      name: newName.trim(),
      unitId: newUnitId,
      categoryId: newCategoryId || null,
      defaultLocationId: newLocationId || null,
    });
  }

  return (
    <Sheet open={Boolean(deal)} title="Match deal to catalog product" onClose={onClose}>
      {deal && (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-4)' }}>
          <div
            style={{
              padding: 'var(--space-3)',
              borderRadius: 'var(--radius-md)',
              background: 'var(--color-surface-2)',
            }}
          >
            <div style={{ fontWeight: 700 }} title={deal.rawName}>
              {deal.displayName}
            </div>
            <div className={uiStyles.rowSecondary}>
              {deal.storeName} · {deal.formattedPrice}
              {deal.brand ? ` · ${deal.brand}` : ''}
            </div>
          </div>

          {error && (
            <div className={uiStyles.alertDanger} role="alert">
              {error}
            </div>
          )}

          <SegmentedControl
            ariaLabel="Match mode"
            value={mode}
            onChange={setMode}
            options={[
              { value: 'search', label: 'Search catalog' },
              { value: 'create', label: 'Create new product' },
            ]}
          />

          {mode === 'search' ? (
            <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-3)' }}>
              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="deal-correct-search">
                  Product name
                </label>
                <input
                  id="deal-correct-search"
                  type="text"
                  className={uiStyles.input}
                  placeholder="Type to search your catalog…"
                  value={searchText}
                  onChange={(e) => setSearchText(e.target.value)}
                />
              </div>

              {searchQuery.isLoading && <div className={uiStyles.rowSecondary}>Searching…</div>}

              {!searchQuery.isLoading && searchText.trim().length > 0 && (searchQuery.data?.items ?? []).length === 0 && (
                <div className={uiStyles.rowSecondary}>
                  No catalog matches for “{searchText.trim()}”. Switch to “Create new product” to add it.
                </div>
              )}

              <ul className={uiStyles.rowList}>
                {(searchQuery.data?.items ?? []).map((hit) => (
                  <li key={hit.productId} className={uiStyles.rowItem} style={{ padding: '0.6rem 0.25rem' }}>
                    <div className={uiStyles.rowMain}>
                      <span className={uiStyles.rowPrimary}>
                        {hit.name}
                        {hit.rankLabel && <Badge>{hit.rankLabel}</Badge>}
                      </span>
                    </div>
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                      disabled={submitting}
                      onClick={() => onSubmitExisting(deal.dealId, hit.productId)}
                    >
                      Select
                    </button>
                  </li>
                ))}
              </ul>
            </div>
          ) : (
            <form onSubmit={handleCreateSubmit} style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-3)' }}>
              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="deal-new-product-name">
                  Product name
                </label>
                <input
                  id="deal-new-product-name"
                  type="text"
                  required
                  className={uiStyles.input}
                  value={newName}
                  onChange={(e) => setNewName(e.target.value)}
                />
              </div>

              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="deal-new-product-unit">
                  Default unit
                </label>
                <select
                  id="deal-new-product-unit"
                  required
                  className={uiStyles.select}
                  value={newUnitId}
                  onChange={(e) => setNewUnitId(e.target.value)}
                >
                  {options.unitOptions.map((u) => (
                    <option key={u.id} value={u.id}>
                      {u.code} — {u.name}
                    </option>
                  ))}
                </select>
              </div>

              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="deal-new-product-category">
                  Category (optional)
                </label>
                <select
                  id="deal-new-product-category"
                  className={uiStyles.select}
                  value={newCategoryId}
                  onChange={(e) => setNewCategoryId(e.target.value)}
                >
                  <option value="">None</option>
                  {options.categoryOptions.map((c) => (
                    <option key={c.id} value={c.id}>
                      {c.name}
                    </option>
                  ))}
                </select>
              </div>

              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="deal-new-product-location">
                  Default location (optional)
                </label>
                <select
                  id="deal-new-product-location"
                  className={uiStyles.select}
                  value={newLocationId}
                  onChange={(e) => setNewLocationId(e.target.value)}
                >
                  <option value="">None</option>
                  {options.locationOptions.map((l) => (
                    <option key={l.id} value={l.id}>
                      {l.name}
                    </option>
                  ))}
                </select>
              </div>

              <button
                type="submit"
                className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
                disabled={submitting || !newName.trim() || !newUnitId}
              >
                {submitting ? 'Creating & matching…' : 'Create product & match'}
              </button>
            </form>
          )}
        </div>
      )}
    </Sheet>
  );
}
