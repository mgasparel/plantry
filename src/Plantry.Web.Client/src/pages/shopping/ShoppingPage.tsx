import { useEffect, useMemo, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/client';
import {
  shoppingApi,
  type ShoppingCategoryOptionDto,
  type ShoppingItemDto,
  type ShoppingProductSearchHitDto,
  type ShoppingUnitOptionDto,
} from '../../api/slice4';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';
import styles from './ShoppingPage.module.css';

function formatNum(value: number | string | null | undefined): string {
  if (value === null || value === undefined || value === '') return '';
  const n = Number(value);
  if (Number.isNaN(n)) return '';
  return Number(n.toFixed(3)).toString();
}

function groupUnitsByDimension(units: ShoppingUnitOptionDto[]): Array<{ dimension: string; items: ShoppingUnitOptionDto[] }> {
  const order = ['Mass', 'Volume', 'Count'];
  const map = new Map<string, ShoppingUnitOptionDto[]>();
  for (const u of units) {
    const dim = u.dimension || 'Other';
    const existing = map.get(dim);
    if (existing) existing.push(u);
    else map.set(dim, [u]);
  }
  return Array.from(map.entries())
    .sort(([a], [b]) => {
      const ia = order.indexOf(a);
      const ib = order.indexOf(b);
      return (ia === -1 ? 99 : ia) - (ib === -1 ? 99 : ib);
    })
    .map(([dimension, items]) => ({ dimension, items }));
}

function CategoryDot({ hue }: { hue: number | string | null | undefined }) {
  const style =
    hue !== null && hue !== undefined
      ? { backgroundColor: `oklch(0.6 0.12 ${Number(hue)})` }
      : { backgroundColor: 'var(--color-border)' };
  return <span className={styles.catDot} style={style} aria-hidden="true" />;
}

interface ShoppingRowProps {
  item: ShoppingItemDto;
  units: ShoppingUnitOptionDto[];
  categories: ShoppingCategoryOptionDto[];
  busy: boolean;
  onToggleCheck: (item: ShoppingItemDto) => void;
  onSaveQty: (itemId: string, quantity: number | null, unitId: string | null) => Promise<void>;
  onSaveNote: (itemId: string, note: string | null) => Promise<void>;
  onRecategorize: (itemId: string, categoryId: string) => Promise<void>;
  onDelete: (itemId: string) => void;
}

function ShoppingRow({
  item,
  units,
  categories,
  busy,
  onToggleCheck,
  onSaveQty,
  onSaveNote,
  onRecategorize,
  onDelete,
}: ShoppingRowProps) {
  const [editingQty, setEditingQty] = useState(false);
  const [qtyText, setQtyText] = useState(formatNum(item.quantity));
  const [unitId, setUnitId] = useState(item.unitId ?? '');
  const [editingNote, setEditingNote] = useState(false);
  const [noteText, setNoteText] = useState(item.note ?? '');
  const [recatOpen, setRecatOpen] = useState(false);

  const groupedUnits = useMemo(() => groupUnitsByDimension(units), [units]);

  useEffect(() => {
    setQtyText(formatNum(item.quantity));
    setUnitId(item.unitId ?? '');
  }, [item.quantity, item.unitId]);

  useEffect(() => {
    setNoteText(item.note ?? '');
  }, [item.note]);

  const qtyLabel =
    item.quantity !== null && item.quantity !== undefined
      ? `${formatNum(item.quantity)}${item.unitCode ? ` ${item.unitCode}` : ''}`
      : item.unitCode
        ? item.unitCode
        : 'qty';

  const canRecategorize = !item.isChecked && !item.categoryName && categories.length > 0;

  async function handleQtySubmit(e: React.FormEvent) {
    e.preventDefault();
    const trimmed = qtyText.trim();
    const parsed = trimmed === '' ? null : Number(trimmed);
    if (parsed !== null && (Number.isNaN(parsed) || parsed <= 0)) return;
    await onSaveQty(item.itemId, parsed, unitId || null);
    setEditingQty(false);
  }

  async function handleNoteSubmit(e: React.FormEvent) {
    e.preventDefault();
    await onSaveNote(item.itemId, noteText.trim() || null);
    setEditingNote(false);
  }

  return (
    <li className={uiStyles.rowItem}>
      <div className={styles.itemRowLeft}>
        <button
          type="button"
          className={`${styles.checkBox} ${item.isChecked ? styles.checkBoxChecked : ''}`}
          aria-label={item.isChecked ? `Uncheck ${item.displayName}` : `Check off ${item.displayName}`}
          aria-pressed={item.isChecked}
          disabled={busy}
          onClick={() => onToggleCheck(item)}
        >
          {item.isChecked ? '✓' : ''}
        </button>

        <div className={uiStyles.rowMain}>
          <div className={uiStyles.rowPrimary}>
            {item.productId ? (
              <Link
                to={`/pantry/products/${item.productId}`}
                className={item.isChecked ? styles.itemCheckedName : undefined}
              >
                {item.displayName}
              </Link>
            ) : (
              <span className={item.isChecked ? styles.itemCheckedName : undefined}>{item.displayName}</span>
            )}
            {item.isFreeText && <Badge>custom</Badge>}
            {!item.isChecked && item.hasDeal && item.dealId && (
              <Link to={`/deals#deal-${item.dealId}`} className={styles.dealLinkBadge}>
                {item.dealStoreName ? `On sale at ${item.dealStoreName} this week` : 'On sale this week'}
              </Link>
            )}
          </div>

          {!item.isChecked && (
            <div className={styles.subLine}>
              {item.hasPantryStock && item.onHand !== null && item.onHand !== undefined && (
                <span
                  className={
                    Number(item.onHand) <= 0
                      ? styles.stockHintOut
                      : item.isLow
                        ? styles.stockHintLow
                        : undefined
                  }
                >
                  {Number(item.onHand) > 0
                    ? `${formatNum(item.onHand)} ${item.pantryUnitCode ?? ''} in pantry${item.isLow ? ' · low' : ''}`
                    : 'out in pantry'}
                </span>
              )}
              {item.attributions.map((attr, idx) => (
                <span key={`${attr.kind}-${idx}`}>
                  {attr.kind === 'Recipe' ? '🍳 ' : ''}
                  {attr.text}
                </span>
              ))}
              {item.note && <span>Note: {item.note}</span>}
            </div>
          )}

          {editingNote && (
            <form className={styles.inlineEditor} onSubmit={(e) => void handleNoteSubmit(e)} style={{ marginTop: 6 }}>
              <input
                type="text"
                className={uiStyles.input}
                value={noteText}
                maxLength={500}
                placeholder="Add a note…"
                aria-label={`Note for ${item.displayName}`}
                onChange={(e) => setNoteText(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Escape') setEditingNote(false);
                }}
              />
              <button type="submit" className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`} disabled={busy}>
                Save
              </button>
              <button
                type="button"
                className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                onClick={() => setEditingNote(false)}
              >
                Cancel
              </button>
            </form>
          )}
        </div>
      </div>

      <div className={uiStyles.rowTrailing}>
        {editingQty ? (
          <form className={styles.inlineEditor} onSubmit={(e) => void handleQtySubmit(e)}>
            <input
              type="number"
              step="any"
              min="0.001"
              className={uiStyles.input}
              style={{ width: 78 }}
              value={qtyText}
              aria-label={`Quantity for ${item.displayName}`}
              onChange={(e) => setQtyText(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Escape') setEditingQty(false);
              }}
            />
            <select
              className={uiStyles.select}
              aria-label={`Unit for ${item.displayName}`}
              value={unitId}
              onChange={(e) => setUnitId(e.target.value)}
            >
              <option value="">no unit</option>
              {groupedUnits.map((g) => (
                <optgroup key={g.dimension} label={g.dimension}>
                  {g.items.map((u) => (
                    <option key={u.unitId} value={u.unitId}>
                      {u.code}
                    </option>
                  ))}
                </optgroup>
              ))}
            </select>
            <button type="submit" className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`} disabled={busy}>
              Save
            </button>
            <button
              type="button"
              className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
              onClick={() => setEditingQty(false)}
            >
              Cancel
            </button>
          </form>
        ) : (
          <button
            type="button"
            className={styles.qtyBtn}
            aria-label={`Edit quantity for ${item.displayName}`}
            disabled={busy}
            onClick={() => setEditingQty(true)}
          >
            {qtyLabel}
          </button>
        )}

        <button
          type="button"
          className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
          aria-label={`Edit note for ${item.displayName}`}
          disabled={busy}
          onClick={() => setEditingNote((v) => !v)}
        >
          Note
        </button>

        {canRecategorize && (
          <div className={styles.recatWrap}>
            <button
              type="button"
              className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
              aria-label={`Categorize ${item.displayName}`}
              aria-expanded={recatOpen}
              disabled={busy}
              onClick={() => setRecatOpen((v) => !v)}
            >
              Category
            </button>
            {recatOpen && (
              <div className={styles.recatPopover} role="menu">
                {categories.map((cat) => (
                  <button
                    key={cat.categoryId}
                    type="button"
                    role="menuitem"
                    className={styles.recatOption}
                    onClick={async () => {
                      setRecatOpen(false);
                      await onRecategorize(item.itemId, cat.categoryId);
                    }}
                  >
                    <CategoryDot hue={cat.hue} />
                    <span>{cat.name}</span>
                  </button>
                ))}
              </div>
            )}
          </div>
        )}

        <button
          type="button"
          className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
          aria-label={`Delete ${item.displayName}`}
          disabled={busy}
          onClick={() => onDelete(item.itemId)}
        >
          Delete
        </button>
      </div>
    </li>
  );
}

export function ShoppingPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [productQuery, setProductQuery] = useState('');
  const [selectedProduct, setSelectedProduct] = useState<ShoppingProductSearchHitDto | null>(null);
  const [dropdownOpen, setDropdownOpen] = useState(false);
  const [freeText, setFreeText] = useState('');
  const [quantity, setQuantity] = useState<string>('1');
  const [unitId, setUnitId] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [hideChecked, setHideChecked] = useState(false);
  const searchWrapRef = useRef<HTMLDivElement>(null);

  const boardQuery = useQuery({
    queryKey: ['shopping'],
    queryFn: () => shoppingApi.get(),
  });

  const searchQuery = useQuery({
    queryKey: ['shopping', 'product-search', productQuery],
    queryFn: () => shoppingApi.searchProducts(productQuery, 20),
    enabled: dropdownOpen,
  });

  useEffect(() => {
    function handleOutsideClick(e: MouseEvent) {
      if (searchWrapRef.current && !searchWrapRef.current.contains(e.target as Node)) {
        setDropdownOpen(false);
      }
    }
    document.addEventListener('mousedown', handleOutsideClick);
    return () => document.removeEventListener('mousedown', handleOutsideClick);
  }, []);

  const invalidateShopping = () => queryClient.invalidateQueries({ queryKey: ['shopping'] });

  const addMutation = useMutation({
    mutationFn: shoppingApi.addItem,
    onSuccess: async () => {
      setFormError(null);
      setSelectedProduct(null);
      setProductQuery('');
      setFreeText('');
      setQuantity('1');
      setUnitId('');
      await invalidateShopping();
    },
    onError: (err) => {
      setFormError(err instanceof ApiError ? err.detail ?? err.message : 'Could not add item.');
    },
  });

  const quickAddMutation = useMutation({
    mutationFn: (productId: string) => shoppingApi.addItem({ productId }),
    onSuccess: async () => {
      await invalidateShopping();
      showToast('Added to shopping list');
    },
  });

  const checkMutation = useMutation({
    mutationFn: (item: ShoppingItemDto) =>
      item.isChecked ? shoppingApi.uncheckItem(item.itemId) : shoppingApi.checkItem(item.itemId),
    onSuccess: invalidateShopping,
  });

  const updateMutation = useMutation({
    mutationFn: ({
      itemId,
      body,
    }: {
      itemId: string;
      body: Parameters<typeof shoppingApi.updateItem>[1];
    }) => shoppingApi.updateItem(itemId, body),
    onSuccess: invalidateShopping,
  });

  const deleteMutation = useMutation({
    mutationFn: (itemId: string) => shoppingApi.deleteItem(itemId),
    onSuccess: invalidateShopping,
  });

  const clearCheckedMutation = useMutation({
    mutationFn: () => shoppingApi.clearChecked(),
    onSuccess: async (res) => {
      await invalidateShopping();
      const count = Number(res.clearedCount);
      showToast(`Cleared ${count} checked ${count === 1 ? 'item' : 'items'}`);
    },
  });

  const data = boardQuery.data;
  const groupedUnits = useMemo(() => groupUnitsByDimension(data?.units ?? []), [data?.units]);

  const anyMutating =
    addMutation.isPending ||
    quickAddMutation.isPending ||
    checkMutation.isPending ||
    updateMutation.isPending ||
    deleteMutation.isPending ||
    clearCheckedMutation.isPending;

  function handleAddSubmit(e: React.FormEvent) {
    e.preventDefault();
    const hasProduct = Boolean(selectedProduct?.productId);
    const trimmedFreeText = freeText.trim();

    if (!hasProduct && !trimmedFreeText) {
      setFormError('Choose a product or enter an item name.');
      return;
    }

    const trimmedQty = quantity.trim();
    const parsedQty = trimmedQty === '' ? null : Number(trimmedQty);
    if (parsedQty !== null && (Number.isNaN(parsedQty) || parsedQty <= 0)) {
      setFormError('Quantity must be greater than zero.');
      return;
    }

    addMutation.mutate({
      productId: hasProduct ? selectedProduct!.productId : null,
      freeText: hasProduct ? null : trimmedFreeText,
      quantity: parsedQty,
      unitId: unitId || null,
    });
  }

  function stepQuantity(delta: number) {
    const current = Number(quantity || '0');
    const next = Math.max(0, (Number.isNaN(current) ? 0 : current) + delta);
    setQuantity(next === 0 ? '' : String(next));
  }

  const estimate = data?.estimate;
  const showEstimateLine = Boolean(
    estimate && (estimate.hasEstimate || Number(estimate.unpricedItemCount) > 0 || Number(estimate.activeDealItemCount) > 0),
  );

  return (
    <div className={uiStyles.page}>
      <PageHeader
        title="Shopping List"
        subtitle="One shared list for your household · grouped by aisle."
        actions={
          data && (
            <div className={styles.summaryStack}>
              <div className={styles.summaryStats}>
                <div className={styles.summaryStat}>
                  <span className={styles.summaryNum}>{Number(data.activeCount)}</span>
                  <span className={styles.summaryLabel}>to buy</span>
                </div>
                <div className={styles.summaryStat}>
                  <span className={`${styles.summaryNum} ${styles.summaryNumDone}`}>{Number(data.checkedCount)}</span>
                  <span className={styles.summaryLabel}>checked</span>
                </div>
                <div className={styles.summaryStat}>
                  <span className={styles.summaryNum}>{Number(data.totalCount)}</span>
                  <span className={styles.summaryLabel}>total</span>
                </div>
              </div>

              {showEstimateLine && estimate && (
                <div className={styles.estimateRow}>
                  {estimate.formattedEstimate && (
                    <span className={styles.estimateChip}>
                      Estimated total <strong>{estimate.formattedEstimate}</strong>
                    </span>
                  )}
                  {Number(estimate.activeDealItemCount) > 0 && (
                    <span className={`${styles.estimateChip} ${styles.estimateChipGood}`}>
                      <strong>
                        {Number(estimate.activeDealItemCount)}{' '}
                        {Number(estimate.activeDealItemCount) === 1 ? 'item' : 'items'}
                      </strong>{' '}
                      on active deals
                    </span>
                  )}
                  {Number(estimate.unpricedItemCount) > 0 && (
                    <span className={styles.estimateChip}>
                      +{Number(estimate.unpricedItemCount)} unpriced{' '}
                      {Number(estimate.unpricedItemCount) === 1 ? 'item' : 'items'}
                    </span>
                  )}
                </div>
              )}
            </div>
          )
        }
      />

      {boardQuery.isError && (
        <div className={uiStyles.alertDanger} role="alert">
          Could not load your shopping list.
        </div>
      )}

      {/* Add item card */}
      <Card title="Add an item">
        <form onSubmit={handleAddSubmit}>
          {formError && (
            <div className={uiStyles.alertDanger} role="alert" style={{ marginBottom: 12 }}>
              {formError}
            </div>
          )}

          <div className={styles.addFormGrid}>
            <div className={uiStyles.field} ref={searchWrapRef}>
              <label className={uiStyles.label} htmlFor="shopping-product-search">
                Catalog product
              </label>
              <div className={styles.searchWrap}>
                <input
                  id="shopping-product-search"
                  type="text"
                  role="combobox"
                  aria-expanded={dropdownOpen}
                  aria-autocomplete="list"
                  className={uiStyles.input}
                  placeholder="Search your catalog…"
                  value={productQuery}
                  onFocus={() => setDropdownOpen(true)}
                  onChange={(e) => {
                    setProductQuery(e.target.value);
                    if (selectedProduct) setSelectedProduct(null);
                    setDropdownOpen(true);
                  }}
                />
                {dropdownOpen && (
                  <ul className={styles.searchPopover} role="listbox">
                    {(searchQuery.data?.items ?? []).length === 0 ? (
                      <li className={styles.searchOption} style={{ cursor: 'default', color: 'var(--color-text-muted)' }}>
                        {searchQuery.isLoading ? 'Searching…' : 'No matching products'}
                      </li>
                    ) : (
                      (searchQuery.data?.items ?? []).map((hit) => (
                        <li key={hit.productId} role="option" aria-selected={selectedProduct?.productId === hit.productId}>
                          <button
                            type="button"
                            className={styles.searchOption}
                            onClick={() => {
                              setSelectedProduct(hit);
                              setProductQuery(hit.name);
                              setDropdownOpen(false);
                              setFormError(null);
                            }}
                          >
                            <span>{hit.name}</span>
                            <span className={styles.searchMeta}>
                              {hit.rankLabel && <span className={styles.rankTag}>{hit.rankLabel}</span>}
                              {hit.isParent && <span className={styles.rankTag}>any variant</span>}
                              {hit.hasStockRecord && hit.onHand !== null && hit.onHand !== undefined && (
                                <span
                                  className={`${styles.stockHint} ${
                                    Number(hit.onHand) <= 0
                                      ? styles.stockHintOut
                                      : hit.isLow
                                        ? styles.stockHintLow
                                        : ''
                                  }`}
                                >
                                  {Number(hit.onHand) > 0
                                    ? `${formatNum(hit.onHand)} ${hit.unitCode ?? ''} in pantry`
                                    : 'out'}
                                </span>
                              )}
                            </span>
                          </button>
                        </li>
                      ))
                    )}
                  </ul>
                )}
              </div>
              {selectedProduct && (
                <div className={styles.selectedPill}>
                  <span>{selectedProduct.name}</span>
                  <button
                    type="button"
                    aria-label="Clear selected product"
                    style={{ border: 'none', background: 'transparent', color: 'inherit', cursor: 'pointer' }}
                    onClick={() => {
                      setSelectedProduct(null);
                      setProductQuery('');
                    }}
                  >
                    ×
                  </button>
                </div>
              )}
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="shopping-custom-item">
                Or custom item
              </label>
              <input
                id="shopping-custom-item"
                type="text"
                maxLength={200}
                className={uiStyles.input}
                placeholder="e.g. Parchment paper"
                value={freeText}
                onChange={(e) => {
                  setFreeText(e.target.value);
                  setFormError(null);
                }}
              />
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="shopping-qty">
                Quantity
              </label>
              <div className={styles.stepper}>
                <button
                  type="button"
                  className={styles.stepperBtn}
                  aria-label="Decrease quantity"
                  onClick={() => stepQuantity(-1)}
                >
                  −
                </button>
                <input
                  id="shopping-qty"
                  type="number"
                  step="any"
                  min="0"
                  className={styles.stepperInput}
                  value={quantity}
                  onChange={(e) => setQuantity(e.target.value)}
                />
                <button
                  type="button"
                  className={styles.stepperBtn}
                  aria-label="Increase quantity"
                  onClick={() => stepQuantity(1)}
                >
                  +
                </button>
              </div>
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="shopping-unit">
                Unit
              </label>
              <select
                id="shopping-unit"
                className={uiStyles.select}
                value={unitId}
                onChange={(e) => setUnitId(e.target.value)}
              >
                <option value="">no unit</option>
                {groupedUnits.map((g) => (
                  <optgroup key={g.dimension} label={g.dimension}>
                    {g.items.map((u) => (
                      <option key={u.unitId} value={u.unitId}>
                        {u.code} — {u.name}
                      </option>
                    ))}
                  </optgroup>
                ))}
              </select>
            </div>

            <button type="submit" className={`${uiStyles.btn} ${uiStyles.btnPrimary}`} disabled={addMutation.isPending}>
              {addMutation.isPending ? 'Adding…' : 'Add'}
            </button>
          </div>
        </form>
      </Card>

      {/* Pantry suggestions strip */}
      {data && data.suggestions.length > 0 && (
        <Card title="Running low in your pantry" badge={<Badge tone="warning">{data.suggestions.length}</Badge>}>
          <div className={styles.suggestionsStrip}>
            {data.suggestions.map((s) => (
              <div key={s.productId} className={styles.suggestionChip}>
                <CategoryDot hue={s.categoryHue} />
                <span className={styles.suggestionName}>{s.name}</span>
                <span className={styles.suggestionMeta}>
                  {s.isFrequentStaple ? 'Frequent staple · no alert' : s.stockLabel}
                </span>
                <button
                  type="button"
                  className={styles.suggestionAddBtn}
                  aria-label={`Add ${s.name} to shopping list`}
                  disabled={quickAddMutation.isPending}
                  onClick={() => quickAddMutation.mutate(s.productId)}
                >
                  +
                </button>
              </div>
            ))}
          </div>
        </Card>
      )}

      {/* Empty list state */}
      {data && Number(data.totalCount) === 0 && (
        <Card>
          <div className={uiStyles.emptyState}>
            <p className={uiStyles.emptyStateTitle}>Your shopping list is empty</p>
            <p className={uiStyles.emptyStateDesc}>
              Add catalog products or custom items above, or pick from your pantry suggestions when items run low.
            </p>
          </div>
        </Card>
      )}

      {/* Grouped unchecked aisles */}
      {data?.groups.map((group) => (
        <Card
          key={group.categoryName}
          title={group.categoryName}
          badge={
            <>
              <CategoryDot hue={group.hue} />
              <Badge>{group.items.length}</Badge>
            </>
          }
          flush
        >
          <ul className={uiStyles.rowList}>
            {group.items.map((item) => (
              <ShoppingRow
                key={item.itemId}
                item={item}
                units={data.units}
                categories={data.categories}
                busy={anyMutating}
                onToggleCheck={(i) => checkMutation.mutate(i)}
                onSaveQty={(id, q, uid) =>
                  updateMutation.mutateAsync({
                    itemId: id,
                    body: { updateQuantity: true, quantity: q, unitId: uid },
                  })
                }
                onSaveNote={(id, n) =>
                  updateMutation.mutateAsync({
                    itemId: id,
                    body: { updateNote: true, note: n },
                  })
                }
                onRecategorize={(id, cid) =>
                  updateMutation.mutateAsync({
                    itemId: id,
                    body: { updateCategory: true, categoryId: cid },
                  })
                }
                onDelete={(id) => deleteMutation.mutate(id)}
              />
            ))}
          </ul>
        </Card>
      ))}

      {/* Uncategorized unchecked items */}
      {data && data.uncategorizedItems.length > 0 && (
        <Card title="Uncategorized" badge={<Badge>{data.uncategorizedItems.length}</Badge>} flush>
          <ul className={uiStyles.rowList}>
            {data.uncategorizedItems.map((item) => (
              <ShoppingRow
                key={item.itemId}
                item={item}
                units={data.units}
                categories={data.categories}
                busy={anyMutating}
                onToggleCheck={(i) => checkMutation.mutate(i)}
                onSaveQty={(id, q, uid) =>
                  updateMutation.mutateAsync({
                    itemId: id,
                    body: { updateQuantity: true, quantity: q, unitId: uid },
                  })
                }
                onSaveNote={(id, n) =>
                  updateMutation.mutateAsync({
                    itemId: id,
                    body: { updateNote: true, note: n },
                  })
                }
                onRecategorize={(id, cid) =>
                  updateMutation.mutateAsync({
                    itemId: id,
                    body: { updateCategory: true, categoryId: cid },
                  })
                }
                onDelete={(id) => deleteMutation.mutate(id)}
              />
            ))}
          </ul>
        </Card>
      )}

      {/* Checked-off items */}
      {data && data.checkedItems.length > 0 && (
        <Card
          title="Checked off"
          badge={<Badge tone="success">{data.checkedItems.length}</Badge>}
          headerActions={
            <>
              <button
                type="button"
                className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                onClick={() => setHideChecked((v) => !v)}
              >
                {hideChecked ? 'Show checked' : 'Hide checked'}
              </button>
              <button
                type="button"
                className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                disabled={clearCheckedMutation.isPending}
                onClick={() => clearCheckedMutation.mutate()}
              >
                Clear {data.checkedItems.length} checked {data.checkedItems.length === 1 ? 'item' : 'items'}
              </button>
            </>
          }
          flush
        >
          {!hideChecked && (
            <ul className={uiStyles.rowList}>
              {data.checkedItems.map((item) => (
                <ShoppingRow
                  key={item.itemId}
                  item={item}
                  units={data.units}
                  categories={data.categories}
                  busy={anyMutating}
                  onToggleCheck={(i) => checkMutation.mutate(i)}
                  onSaveQty={(id, q, uid) =>
                    updateMutation.mutateAsync({
                      itemId: id,
                      body: { updateQuantity: true, quantity: q, unitId: uid },
                    })
                  }
                  onSaveNote={(id, n) =>
                    updateMutation.mutateAsync({
                      itemId: id,
                      body: { updateNote: true, note: n },
                    })
                  }
                  onRecategorize={(id, cid) =>
                    updateMutation.mutateAsync({
                      itemId: id,
                      body: { updateCategory: true, categoryId: cid },
                    })
                  }
                  onDelete={(id) => deleteMutation.mutate(id)}
                />
              ))}
            </ul>
          )}
        </Card>
      )}
    </div>
  );
}
