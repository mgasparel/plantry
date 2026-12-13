import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  takeStockApi,
  type TakeStockProductSearchHitDto,
  type TakeStockUnitMetaDto,
  type TakeStockWalkResponse,
} from '../../api/slice5';
import { Badge, SegmentedControl, Sheet, uiStyles } from '../../components/ui/Primitives';
import {
  isRowDirty,
  isRowDown,
  matchRecord,
  parseClampedCount,
  type TakeStockLotPanelDraft,
  type TakeStockRowState,
} from './takeStockLogic';
import styles from './TakeStockPage.module.css';

function groupUnitsByDimension(
  units: TakeStockUnitMetaDto[],
): Array<{ dimension: string; items: TakeStockUnitMetaDto[] }> {
  const order = ['Mass', 'Volume', 'Count'];
  const map = new Map<string, TakeStockUnitMetaDto[]>();
  for (const u of units) {
    const dim = u.dimension || 'Other';
    const arr = map.get(dim);
    if (arr) arr.push(u);
    else map.set(dim, [u]);
  }
  return [...map.entries()]
    .sort(([a], [b]) => {
      const ia = order.indexOf(a);
      const ib = order.indexOf(b);
      return (ia === -1 ? 99 : ia) - (ib === -1 ? 99 : ib);
    })
    .map(([dimension, items]) => ({ dimension, items }));
}

export function AdjusterSheet({
  locationId,
  row,
  lotDraft,
  savingConversion,
  conversionError,
  onChangeRow,
  onChangeLotDraft,
  onSaveConversion,
  onDone,
  onCancel,
}: {
  locationId: string;
  row: TakeStockRowState | null;
  lotDraft: TakeStockLotPanelDraft | undefined;
  savingConversion: boolean;
  conversionError: string | null;
  onChangeRow: (next: TakeStockRowState) => void;
  onChangeLotDraft: (productId: string, next: TakeStockLotPanelDraft) => void;
  onSaveConversion: (row: TakeStockRowState, factor: number) => void;
  onDone: () => void;
  onCancel: () => void;
}) {
  const [lotsExpanded, setLotsExpanded] = useState(false);

  useEffect(() => {
    setLotsExpanded(false);
  }, [row?.productId]);

  const lotsQuery = useQuery({
    queryKey: ['take-stock', 'lots', locationId, row?.productId],
    queryFn: () => takeStockApi.listLots(locationId, row!.productId),
    enabled: Boolean(row && lotsExpanded && !lotDraft?.loaded && row.hasActiveStock),
    gcTime: 0,
  });

  useEffect(() => {
    if (!row || !lotsExpanded || !lotsQuery.data || lotsQuery.isFetching || lotDraft?.loaded) return;
    onChangeLotDraft(row.productId, {
      loaded: true,
      lots: lotsQuery.data.lots.map((l) => ({
        entryId: l.entryId,
        originalQuantity: Number(l.quantity),
        amount: Number(l.quantity),
        unitId: l.unitId,
        unitCode: l.unitCode,
        originalExpiry: l.expiryDate ?? '',
        expiryDate: l.expiryDate ?? '',
        reason: 'Correction',
        isOpen: l.isOpen,
      })),
      foundAmount: '',
      foundExpiry: '',
    });
  }, [lotsExpanded, lotsQuery.data, lotsQuery.isFetching, row, lotDraft?.loaded, onChangeLotDraft]);

  if (!row) return null;

  const dirty = isRowDirty(row);
  const down = isRowDown(row);
  const differentUnit = row.unitId !== row.recordedUnit.unitId;

  function handleConvSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (!row) return;
    const factor = Number.parseFloat(row.convFactor);
    if (Number.isNaN(factor) || factor <= 0) return;
    onSaveConversion(row, factor);
  }

  return (
    <Sheet open={Boolean(row)} title={row.productName} onClose={onCancel}>
      <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-4)' }}>
        <div className={uiStyles.rowSecondary}>
          On record: <strong>{row.recorded}</strong> {row.recordedUnit.code}
        </div>

        <div className={styles.bigStepper}>
          <button
            type="button"
            className={styles.bigStepperBtn}
            aria-label="Decrease counted quantity"
            onClick={() =>
              onChangeRow({ ...row, counted: Math.max(0, row.counted - 1), failed: false, failMsg: null })
            }
          >
            −
          </button>
          <input
            type="number"
            step="any"
            min="0"
            aria-label="Counted quantity"
            className={`${uiStyles.input} ${styles.bigStepperInput}`}
            value={row.counted}
            onChange={(e) =>
              onChangeRow({
                ...row,
                counted: parseClampedCount(e.target.value, row.recorded),
                failed: false,
                failMsg: null,
              })
            }
          />
          <button
            type="button"
            className={styles.bigStepperBtn}
            aria-label="Increase counted quantity"
            onClick={() =>
              onChangeRow({ ...row, counted: row.counted + 1, failed: false, failMsg: null })
            }
          >
            +
          </button>
          {row.supportedUnits.length > 1 ? (
            <select
              className={uiStyles.select}
              aria-label="Count unit"
              value={row.unitId}
              onChange={(e) => {
                const nextId = e.target.value;
                const found = row.supportedUnits.find((u) => u.unitId === nextId);
                onChangeRow({
                  ...row,
                  unitId: nextId,
                  unitCode: found?.code ?? row.unitCode,
                  failed: false,
                  failMsg: null,
                });
              }}
            >
              {row.supportedUnits.map((u) => (
                <option key={u.unitId} value={u.unitId}>
                  {u.code}
                </option>
              ))}
            </select>
          ) : (
            <span style={{ fontWeight: 700, padding: '0 8px' }}>{row.unitCode}</span>
          )}
        </div>

        <div className={styles.chipRow}>
          <button
            type="button"
            className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
            onClick={() => onChangeRow({ ...row, counted: 0, failed: false, failMsg: null })}
          >
            None left
          </button>
          {!row.isNewRow && (
            <button
              type="button"
              className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
              onClick={() => onChangeRow(matchRecord(row))}
            >
              Matches record ({row.recorded} {row.recordedUnit.code})
            </button>
          )}
        </div>

        {(down || differentUnit) && (
          <div className={uiStyles.field}>
            <span className={uiStyles.label}>{differentUnit ? 'Reason if the count decreases' : 'Why is there less?'}</span>
            <SegmentedControl
              ariaLabel="Decrease reason"
              value={row.reason}
              onChange={(reason) => onChangeRow({ ...row, reason })}
              options={[
                { value: 'Correction', label: 'Correction' },
                { value: 'Consumed', label: 'Used it' },
                { value: 'Discarded', label: 'Spoiled' },
              ]}
            />
          </div>
        )}

        {dirty && !down && (
          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="take-stock-expiry">
              Expiry date for found stock (optional)
            </label>
            <input
              id="take-stock-expiry"
              type="date"
              className={uiStyles.input}
              value={row.expiryDate}
              onChange={(e) => onChangeRow({ ...row, expiryDate: e.target.value })}
            />
          </div>
        )}

        {row.needsConversion && (
          <form className={styles.conversionBox} onSubmit={handleConvSubmit}>
            <strong style={{ fontSize: 'var(--font-size-sm)' }}>Unit conversion needed</strong>
            <span className={uiStyles.rowSecondary}>
              Tell Plantry how many {row.convToCode} are in 1 {row.convFromCode}.
            </span>
            {conversionError && (
              <div className={uiStyles.alertDanger} role="alert">
                {conversionError}
              </div>
            )}
            <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
              <span>1 {row.convFromCode} =</span>
              <input
                type="number"
                step="any"
                min="0.0001"
                required
                aria-label="Conversion factor"
                className={uiStyles.input}
                style={{ width: 100 }}
                value={row.convFactor}
                onChange={(e) => onChangeRow({ ...row, convFactor: e.target.value })}
              />
              <span>{row.convToCode}</span>
              <button
                type="submit"
                className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                disabled={savingConversion}
              >
                {savingConversion ? 'Saving…' : 'Save conversion'}
              </button>
            </div>
          </form>
        )}

        {row.hasActiveStock && (
          <div className={styles.lotBox}>
            <button
              type="button"
              className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
              style={{ alignSelf: 'flex-start' }}
              onClick={() => setLotsExpanded((v) => !v)}
            >
              {lotsExpanded ? 'Hide individual lots' : 'Adjust individual lots & expiries'}
            </button>

            {lotsExpanded && (
              <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-3)' }}>
                {lotsQuery.isLoading && <span className={uiStyles.rowSecondary}>Loading lots…</span>}
                {lotDraft?.loaded && lotDraft.lots.length === 0 && (
                  <span className={uiStyles.rowSecondary}>No active lots at this location.</span>
                )}
                {lotDraft?.loaded &&
                  lotDraft.lots.map((lot, idx) => {
                    const drop = lot.originalQuantity - lot.amount;
                    return (
                      <div key={lot.entryId} className={styles.lotCard}>
                        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                          <strong style={{ fontSize: 'var(--font-size-xs)' }}>
                            Lot {idx + 1} · {lot.originalQuantity} {lot.unitCode}
                          </strong>
                          {lot.isOpen && <Badge tone="info">Opened</Badge>}
                        </div>

                        <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
                          <div className={uiStyles.field}>
                            <label className={uiStyles.label} htmlFor={`lot-qty-${lot.entryId}`}>
                              Counted ({lot.unitCode})
                            </label>
                            <input
                              id={`lot-qty-${lot.entryId}`}
                              type="number"
                              step="any"
                              min="0"
                              max={lot.originalQuantity}
                              className={uiStyles.input}
                              value={lot.amount}
                              onChange={(e) => {
                                const parsed = parseClampedCount(e.target.value, lot.originalQuantity);
                                const clamped = Math.min(lot.originalQuantity, parsed);
                                onChangeLotDraft(row.productId, {
                                  ...lotDraft,
                                  lots: lotDraft.lots.map((l) =>
                                    l.entryId === lot.entryId ? { ...l, amount: clamped } : l,
                                  ),
                                });
                              }}
                            />
                          </div>

                          <div className={uiStyles.field}>
                            <label className={uiStyles.label} htmlFor={`lot-exp-${lot.entryId}`}>
                              Expiry date
                            </label>
                            <input
                              id={`lot-exp-${lot.entryId}`}
                              type="date"
                              className={uiStyles.input}
                              value={lot.expiryDate}
                              onChange={(e) =>
                                onChangeLotDraft(row.productId, {
                                  ...lotDraft,
                                  lots: lotDraft.lots.map((l) =>
                                    l.entryId === lot.entryId ? { ...l, expiryDate: e.target.value } : l,
                                  ),
                                })
                              }
                            />
                          </div>
                        </div>

                        {drop > 0 && (
                          <SegmentedControl
                            ariaLabel={`Drop reason for lot ${idx + 1}`}
                            value={lot.reason}
                            onChange={(reason) =>
                              onChangeLotDraft(row.productId, {
                                ...lotDraft,
                                lots: lotDraft.lots.map((l) =>
                                  l.entryId === lot.entryId ? { ...l, reason } : l,
                                ),
                              })
                            }
                            options={[
                              { value: 'Correction', label: 'Correction' },
                              { value: 'Consumed', label: 'Used it' },
                              { value: 'Discarded', label: 'Spoiled' },
                            ]}
                          />
                        )}
                      </div>
                    );
                  })}

                {lotDraft?.loaded && (
                  <div className={styles.lotCard}>
                    <strong style={{ fontSize: 'var(--font-size-xs)' }}>Found extra stock</strong>
                    <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 8 }}>
                      <div className={uiStyles.field}>
                        <label className={uiStyles.label} htmlFor="lot-found-amount">
                          Amount ({row.unitCode})
                        </label>
                        <input
                          id="lot-found-amount"
                          type="number"
                          step="any"
                          min="0"
                          className={uiStyles.input}
                          placeholder="0"
                          value={lotDraft.foundAmount}
                          onChange={(e) =>
                            onChangeLotDraft(row.productId, {
                              ...lotDraft,
                              foundAmount: e.target.value,
                            })
                          }
                        />
                      </div>
                      <div className={uiStyles.field}>
                        <label className={uiStyles.label} htmlFor="lot-found-expiry">
                          Expiry (optional)
                        </label>
                        <input
                          id="lot-found-expiry"
                          type="date"
                          className={uiStyles.input}
                          value={lotDraft.foundExpiry}
                          onChange={(e) =>
                            onChangeLotDraft(row.productId, {
                              ...lotDraft,
                              foundExpiry: e.target.value,
                            })
                          }
                        />
                      </div>
                    </div>
                  </div>
                )}
              </div>
            )}
          </div>
        )}

        <div className={styles.sheetFooter}>
          <button type="button" className={`${uiStyles.btn} ${uiStyles.btnGhost}`} onClick={onCancel}>
            Cancel
          </button>
          {!row.pendingAddPayload && (
            <button type="button" className={`${uiStyles.btn} ${uiStyles.btnPrimary}`} onClick={onDone}>
              Done
            </button>
          )}
        </div>
      </div>
    </Sheet>
  );
}

export function QuickAddItemSheet({
  open,
  walk,
  submitting,
  error,
  onClose,
  onPickExisting,
  onCreateNew,
}: {
  open: boolean;
  walk: TakeStockWalkResponse;
  submitting: boolean;
  error: string | null;
  onClose: () => void;
  onPickExisting: (payload: {
    hit: TakeStockProductSearchHitDto;
    count: number;
    unitId: string;
    unitCode: string;
    expiryDate: string;
  }) => void;
  onCreateNew: (payload: {
    name: string;
    defaultUnitId: string;
    countedValue: number;
    countedUnitId: string;
    newGroupId: string | null;
    newGroupName: string | null;
    categoryId: string | null;
    defaultLocationId: string | null;
    expiryDate: string | null;
  }) => void;
}) {
  const [mode, setMode] = useState<'search' | 'create'>('search');
  const [searchText, setSearchText] = useState('');
  const [selectedHit, setSelectedHit] = useState<TakeStockProductSearchHitDto | null>(null);
  const [addCount, setAddCount] = useState('1');
  const [addUnitId, setAddUnitId] = useState('');
  const [expiryDate, setExpiryDate] = useState('');

  // Create fields
  const [newName, setNewName] = useState('');
  const [defaultUnitId, setDefaultUnitId] = useState('');
  const [categoryId, setCategoryId] = useState('');
  const [defaultLocationId, setDefaultLocationId] = useState('');
  const [groupMode, setGroupMode] = useState<'none' | 'existing' | 'new'>('none');
  const [groupId, setGroupId] = useState('');
  const [newGroupName, setNewGroupName] = useState('');

  const groupedUnits = useMemo(() => groupUnitsByDimension(walk.units), [walk.units]);

  useEffect(() => {
    if (open) {
      setMode('search');
      setSearchText('');
      setSelectedHit(null);
      setAddCount('1');
      const firstUnit = walk.units[0]?.id ?? '';
      setAddUnitId(firstUnit);
      setDefaultUnitId(firstUnit);
      setExpiryDate('');
      setNewName('');
      setCategoryId('');
      setDefaultLocationId('');
      setGroupMode('none');
      setGroupId('');
      setNewGroupName('');
    }
  }, [open, walk.units]);

  const searchQuery = useQuery({
    queryKey: ['take-stock', 'product-search', searchText],
    queryFn: () => takeStockApi.searchProducts(searchText),
    enabled: open && mode === 'search' && searchText.trim().length > 0,
  });

  function handleExistingSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedHit) return;
    const count = parseClampedCount(addCount, 0);
    const chosenUnitId = addUnitId || selectedHit.defaultUnitId;
    const chosenUnitCode =
      walk.units.find((u) => u.id === chosenUnitId)?.code ?? selectedHit.defaultUnitCode;
    onPickExisting({
      hit: selectedHit,
      count,
      unitId: chosenUnitId,
      unitCode: chosenUnitCode,
      expiryDate,
    });
  }

  function handleCreateSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (!newName.trim() || !defaultUnitId) return;
    const count = parseClampedCount(addCount, 0);
    onCreateNew({
      name: newName.trim(),
      defaultUnitId,
      countedValue: count,
      countedUnitId: addUnitId || defaultUnitId,
      newGroupId: groupMode === 'existing' && groupId ? groupId : null,
      newGroupName: groupMode === 'new' && newGroupName.trim() ? newGroupName.trim() : null,
      categoryId: categoryId || null,
      defaultLocationId: defaultLocationId || null,
      expiryDate: expiryDate || null,
    });
  }

  return (
    <Sheet open={open} title={`Add item to ${walk.locationName}`} onClose={onClose}>
      <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-4)' }}>
        {error && (
          <div className={uiStyles.alertDanger} role="alert">
            {error}
          </div>
        )}

        <SegmentedControl
          ariaLabel="Add item mode"
          value={mode}
          onChange={setMode}
          options={[
            { value: 'search', label: 'Search catalog' },
            { value: 'create', label: 'Create new product' },
          ]}
        />

        {mode === 'search' ? (
          <form onSubmit={handleExistingSubmit} style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-3)' }}>
            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="ts-search-input">
                Product
              </label>
              <input
                id="ts-search-input"
                type="text"
                className={uiStyles.input}
                placeholder="Search tracked products…"
                value={searchText}
                onChange={(e) => {
                  setSearchText(e.target.value);
                  setSelectedHit(null);
                }}
              />
            </div>

            {!selectedHit && searchText.trim().length > 0 && (
              <ul className={uiStyles.rowList}>
                {(searchQuery.data?.items ?? []).map((hit) => (
                  <li key={hit.productId} className={uiStyles.rowItem} style={{ padding: '0.5rem 0.25rem' }}>
                    <span className={uiStyles.rowPrimary}>
                      {hit.name}
                      {hit.rankLabel && <Badge>{hit.rankLabel}</Badge>}
                    </span>
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                      onClick={() => {
                        setSelectedHit(hit);
                        setSearchText(hit.name);
                        setAddUnitId(hit.defaultUnitId);
                      }}
                    >
                      Pick
                    </button>
                  </li>
                ))}
              </ul>
            )}

            {selectedHit && (
              <>
                <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 10 }}>
                  <div className={uiStyles.field}>
                    <label className={uiStyles.label} htmlFor="ts-existing-count">
                      Counted
                    </label>
                    <input
                      id="ts-existing-count"
                      type="number"
                      step="any"
                      min="0"
                      className={uiStyles.input}
                      value={addCount}
                      onChange={(e) => setAddCount(e.target.value)}
                    />
                  </div>
                  <div className={uiStyles.field}>
                    <label className={uiStyles.label} htmlFor="ts-existing-unit">
                      Unit
                    </label>
                    <select
                      id="ts-existing-unit"
                      className={uiStyles.select}
                      value={addUnitId}
                      onChange={(e) => setAddUnitId(e.target.value)}
                    >
                      {groupedUnits.map((g) => (
                        <optgroup key={g.dimension} label={g.dimension}>
                          {g.items.map((u) => (
                            <option key={u.id} value={u.id}>
                              {u.code} — {u.name}
                            </option>
                          ))}
                        </optgroup>
                      ))}
                    </select>
                  </div>
                </div>

                <div className={uiStyles.field}>
                  <label className={uiStyles.label} htmlFor="ts-existing-expiry">
                    Expiry date (optional)
                  </label>
                  <input
                    id="ts-existing-expiry"
                    type="date"
                    className={uiStyles.input}
                    value={expiryDate}
                    onChange={(e) => setExpiryDate(e.target.value)}
                  />
                </div>

                <button type="submit" className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}>
                  Add to walk
                </button>
              </>
            )}
          </form>
        ) : (
          <form onSubmit={handleCreateSubmit} style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-3)' }}>
            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="ts-new-name">
                Product name
              </label>
              <input
                id="ts-new-name"
                type="text"
                required
                className={uiStyles.input}
                value={newName}
                onChange={(e) => setNewName(e.target.value)}
              />
            </div>

            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 10 }}>
              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="ts-new-default-unit">
                  Default unit
                </label>
                <select
                  id="ts-new-default-unit"
                  required
                  className={uiStyles.select}
                  value={defaultUnitId}
                  onChange={(e) => {
                    setDefaultUnitId(e.target.value);
                    setAddUnitId(e.target.value);
                  }}
                >
                  {groupedUnits.map((g) => (
                    <optgroup key={g.dimension} label={g.dimension}>
                      {g.items.map((u) => (
                        <option key={u.id} value={u.id}>
                          {u.code} — {u.name}
                        </option>
                      ))}
                    </optgroup>
                  ))}
                </select>
              </div>

              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="ts-new-category">
                  Category (optional)
                </label>
                <select
                  id="ts-new-category"
                  className={uiStyles.select}
                  value={categoryId}
                  onChange={(e) => setCategoryId(e.target.value)}
                >
                  <option value="">None</option>
                  {walk.categories.map((c) => (
                    <option key={c.id} value={c.id}>
                      {c.name}
                    </option>
                  ))}
                </select>
              </div>
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="ts-new-default-location">
                Default location (optional)
              </label>
              <select
                id="ts-new-default-location"
                className={uiStyles.select}
                value={defaultLocationId}
                onChange={(e) => setDefaultLocationId(e.target.value)}
              >
                <option value="">None</option>
                {walk.locations.map((l) => (
                  <option key={l.id} value={l.id}>
                    {l.name}
                  </option>
                ))}
              </select>
            </div>

            <div className={uiStyles.field}>
              <span className={uiStyles.label}>Product group (optional)</span>
              <SegmentedControl
                ariaLabel="Product group mode"
                value={groupMode}
                onChange={setGroupMode}
                options={[
                  { value: 'none', label: 'Standalone' },
                  { value: 'existing', label: 'Existing group' },
                  { value: 'new', label: 'New group' },
                ]}
              />
              {groupMode === 'existing' && (
                <select
                  className={uiStyles.select}
                  aria-label="Existing group"
                  value={groupId}
                  onChange={(e) => setGroupId(e.target.value)}
                >
                  <option value="">Choose group…</option>
                  {walk.groups.map((g) => (
                    <option key={g.id} value={g.id}>
                      {g.name}
                    </option>
                  ))}
                </select>
              )}
              {groupMode === 'new' && (
                <input
                  type="text"
                  className={uiStyles.input}
                  placeholder="New group name"
                  aria-label="New group name"
                  value={newGroupName}
                  onChange={(e) => setNewGroupName(e.target.value)}
                />
              )}
            </div>

            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 10 }}>
              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="ts-new-count">
                  Opening count
                </label>
                <input
                  id="ts-new-count"
                  type="number"
                  step="any"
                  min="0"
                  className={uiStyles.input}
                  value={addCount}
                  onChange={(e) => setAddCount(e.target.value)}
                />
              </div>
              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="ts-new-count-unit">
                  Count unit
                </label>
                <select
                  id="ts-new-count-unit"
                  className={uiStyles.select}
                  value={addUnitId}
                  onChange={(e) => setAddUnitId(e.target.value)}
                >
                  {groupedUnits.map((g) => (
                    <optgroup key={g.dimension} label={g.dimension}>
                      {g.items.map((u) => (
                        <option key={u.id} value={u.id}>
                          {u.code} — {u.name}
                        </option>
                      ))}
                    </optgroup>
                  ))}
                </select>
              </div>
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="ts-new-expiry">
                Expiry date (optional)
              </label>
              <input
                id="ts-new-expiry"
                type="date"
                className={uiStyles.input}
                value={expiryDate}
                onChange={(e) => setExpiryDate(e.target.value)}
              />
            </div>

            <button
              type="submit"
              className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
              disabled={submitting || !newName.trim() || !defaultUnitId}
            >
              {submitting ? 'Creating…' : 'Create & add'}
            </button>
          </form>
        )}
      </div>
    </Sheet>
  );
}
