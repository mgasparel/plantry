export interface TakeStockUnitChoice {
  unitId: string;
  code: string;
}

export interface TakeStockPendingAddPayload {
  name: string;
  defaultUnitId: string;
  countedValue: number;
  countedUnitId: string;
  newGroupId: string | null;
  newGroupName: string | null;
  categoryId: string | null;
  defaultLocationId: string | null;
  expiryDate: string | null;
}

export interface TakeStockRowState {
  productId: string;
  productName: string;
  recorded: number;
  recordedUnit: TakeStockUnitChoice;
  counted: number;
  unitId: string;
  unitCode: string;
  hasActiveStock: boolean;
  supportedUnits: TakeStockUnitChoice[];
  categoryName: string | null;
  categorySortOrder: number;
  reason: 'Correction' | 'Consumed' | 'Discarded';
  expiryDate: string;
  confirmed: boolean;
  isNewRow: boolean;
  failed: boolean;
  failMsg: string | null;
  needsConversion: boolean;
  convFromUnitId: string;
  convFromCode: string;
  convToUnitId: string;
  convToCode: string;
  convFactor: string;
  pendingAddPayload?: TakeStockPendingAddPayload;
}

export interface TakeStockSaveResultItem {
  productId: string;
  isSuccess: boolean;
  error?: string | null;
  needsConversion?: boolean;
  fromUnitId?: string | null;
  fromUnitCode?: string | null;
  toUnitId?: string | null;
  toUnitCode?: string | null;
}

export interface TakeStockLotDraftRow {
  entryId: string;
  originalQuantity: number;
  amount: number;
  unitId: string;
  unitCode: string;
  originalExpiry: string;
  expiryDate: string;
  reason: 'Correction' | 'Consumed' | 'Discarded';
  isOpen: boolean;
}

export interface TakeStockLotPanelDraft {
  loaded: boolean;
  lots: TakeStockLotDraftRow[];
  foundAmount: string;
  foundExpiry: string;
}

export function isRowDirty(row: TakeStockRowState): boolean {
  return row.counted !== row.recorded || row.unitId !== row.recordedUnit.unitId;
}

export function isRowDown(row: TakeStockRowState): boolean {
  return row.unitId === row.recordedUnit.unitId && row.counted < row.recorded;
}

export function matchRecord(row: TakeStockRowState): TakeStockRowState {
  return {
    ...row,
    counted: row.recorded,
    unitId: row.recordedUnit.unitId,
    unitCode: row.recordedUnit.code,
    failed: false,
    failMsg: null,
    needsConversion: false,
  };
}

export function parseClampedCount(raw: string | number, fallbackRecorded: number): number {
  const parsed = typeof raw === 'number' ? raw : Number.parseFloat(raw);
  return Number.isNaN(parsed) ? fallbackRecorded : Math.max(0, parsed);
}

export function rowStatus(row: TakeStockRowState): 'todo' | 'ok' | 'chg' {
  if (isRowDirty(row)) return 'chg';
  if (row.confirmed) return 'ok';
  return 'todo';
}

export function toggleRowCheck(row: TakeStockRowState): TakeStockRowState {
  const status = rowStatus(row);
  if (status === 'chg' && !row.isNewRow) {
    return confirmRow(matchRecord(row));
  }
  return {
    ...row,
    confirmed: status !== 'ok',
  };
}

export function confirmRow(row: TakeStockRowState): TakeStockRowState {
  return { ...row, confirmed: true };
}

export function groupRowsByCategory(
  rows: readonly TakeStockRowState[],
): Array<{ name: string; sortOrder: number; items: TakeStockRowState[] }> {
  const groups = new Map<string, { name: string; sortOrder: number; items: TakeStockRowState[] }>();
  for (const row of rows) {
    const name = row.categoryName || 'Other';
    const sortOrder = row.categoryName ? row.categorySortOrder : Number.MAX_SAFE_INTEGER;
    const existing = groups.get(name);
    if (existing) {
      existing.items.push(row);
    } else {
      groups.set(name, { name, sortOrder, items: [row] });
    }
  }
  return [...groups.values()].sort((a, b) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name));
}

export function readyToSaveCount(dirtyRowCount: number, dirtyLotProductIds: ReadonlySet<string>): number {
  return dirtyRowCount + dirtyLotProductIds.size;
}

export function buildSaveItems(dirtyRows: readonly TakeStockRowState[]): Array<{
  productId: string;
  countedValue: number;
  countedUnitId: string;
  reason: string;
  expiryDate: string | null;
}> {
  return dirtyRows.map((r) => ({
    productId: r.productId,
    countedValue: r.counted,
    countedUnitId: r.unitId,
    reason: r.reason,
    expiryDate: !isRowDown(r) && r.expiryDate ? r.expiryDate : null,
  }));
}

export function reconcileSaveResults(
  rows: readonly TakeStockRowState[],
  results: readonly TakeStockSaveResultItem[],
): { rows: TakeStockRowState[]; saved: number; failed: number; needsConversion: number } {
  const byId = new Map(results.map((r) => [r.productId, r]));
  let saved = 0;
  let failed = 0;
  let needsConversion = 0;

  const nextRows = rows.map((row) => {
    const res = byId.get(row.productId);
    if (!res) return row;

    if (res.isSuccess) {
      saved++;
      return {
        ...row,
        recorded: row.counted,
        recordedUnit: { unitId: row.unitId, code: row.unitCode },
        hasActiveStock: row.counted > 0,
        failed: false,
        failMsg: null,
        needsConversion: false,
        confirmed: true,
      };
    }

    if (res.needsConversion) {
      needsConversion++;
      return {
        ...row,
        needsConversion: true,
        convFromUnitId: res.fromUnitId ?? row.unitId,
        convFromCode: res.fromUnitCode ?? '',
        convToUnitId: res.toUnitId ?? '',
        convToCode: res.toUnitCode ?? '',
        failed: false,
        failMsg: null,
      };
    }

    failed++;
    return {
      ...row,
      failed: true,
      failMsg: res.error ?? 'Failed to save',
      needsConversion: false,
    };
  });

  return { rows: nextRows, saved, failed, needsConversion };
}

export function resolveConversionUnitRestore(
  row: Pick<TakeStockRowState, 'unitId' | 'convFromUnitId' | 'convToUnitId'>,
): string | null {
  if (!row.convFromUnitId) return null;
  if (row.convToUnitId === row.unitId) return null;
  return row.convFromUnitId;
}

export function saveStatusMessage(outcome: { ok: boolean; status?: number; saved?: number; failed?: number }): string {
  const saved = outcome.saved ?? 0;
  const failed = outcome.failed ?? 0;
  if (!outcome.ok) return `Save failed (${outcome.status ?? 0}) — please try again`;
  if (failed === 0) return saved === 1 ? '1 item updated' : `${saved} items updated`;
  if (saved === 0) return 'Save failed — please try again';
  return `${saved} saved, ${failed} failed — retry the highlighted rows`;
}

export function mergeSheetUnitIntoRow(
  row: TakeStockRowState,
  detail: { addCount?: number | string; addUnitId?: string; addUnitCode?: string; expiryDate?: string },
): TakeStockRowState {
  const parsed = Number.parseFloat(String(detail.addCount ?? 0));
  const newCounted = Number.isNaN(parsed) ? 0 : Math.max(0, parsed);
  let supportedUnits = row.supportedUnits;
  let unitId = row.unitId;
  let unitCode = row.unitCode;

  if (detail.addUnitId) {
    unitId = detail.addUnitId;
    if (detail.addUnitCode && !supportedUnits.some((u) => u.unitId === detail.addUnitId)) {
      supportedUnits = [...supportedUnits, { unitId: detail.addUnitId, code: detail.addUnitCode }];
    }
    if (detail.addUnitCode) unitCode = detail.addUnitCode;
  }

  return {
    ...row,
    counted: newCounted,
    unitId,
    unitCode,
    supportedUnits,
    expiryDate: detail.expiryDate ?? '',
    failed: false,
    failMsg: null,
    needsConversion: false,
  };
}

export function shouldShowMarkCounted(dirtyCount: number, rowCount: number, markedThisSession: boolean): boolean {
  return dirtyCount === 0 && rowCount > 0 && !markedThisSession;
}

export function buildPendingAddReplayBody(
  row: TakeStockRowState & { pendingAddPayload: TakeStockPendingAddPayload },
  factor: number,
): TakeStockPendingAddPayload & { conversionFactor: number } {
  return {
    ...row.pendingAddPayload,
    countedValue: row.counted,
    countedUnitId: row.unitId || row.pendingAddPayload.countedUnitId,
    conversionFactor: factor,
  };
}

export function isLotDraftDirty(draft: TakeStockLotPanelDraft | undefined): boolean {
  if (!draft || !draft.loaded) return false;
  const found = Number.parseFloat(draft.foundAmount);
  if (!Number.isNaN(found) && found > 0) return true;
  return draft.lots.some((l) => l.amount !== l.originalQuantity || l.expiryDate !== l.originalExpiry);
}

// The server commits each accepted adjustment, even when a sibling fails.
// A reduction is a delta and found stock is an addition, so neither is safe to replay.
export function removeSavedAdjustments(
  draft: TakeStockLotPanelDraft,
  results: readonly { entryId: string | null; isSuccess: boolean }[],
): TakeStockLotPanelDraft {
  const saved = new Set(results.filter((r) => r.isSuccess).map((r) => r.entryId));
  return {
    ...draft,
    lots: draft.lots.flatMap((lot) => {
      if (!saved.has(lot.entryId)) return [lot];
      if (lot.amount === 0) return [];
      return [{ ...lot, originalQuantity: lot.amount, originalExpiry: lot.expiryDate }];
    }),
    foundAmount: saved.has(null) ? '' : draft.foundAmount,
    foundExpiry: saved.has(null) ? '' : draft.foundExpiry,
  };
}

export function buildLotAdjustments(draft: TakeStockLotPanelDraft, foundUnitId: string): Array<{
  entryId: string | null;
  amount: number;
  unitId: string;
  reason: string | null;
  expiryDate: string | null;
  setExpiry: boolean;
}> {
  const items: Array<{
    entryId: string | null;
    amount: number;
    unitId: string;
    reason: string | null;
    expiryDate: string | null;
    setExpiry: boolean;
  }> = [];

  for (const lot of draft.lots) {
    const delta = Math.max(0, lot.originalQuantity - lot.amount);
    const expiryChanged = lot.expiryDate !== lot.originalExpiry;
    if (delta > 0 || expiryChanged) {
      items.push({
        entryId: lot.entryId,
        amount: delta,
        unitId: lot.unitId,
        reason: delta > 0 ? lot.reason : 'Correction',
        expiryDate: expiryChanged ? lot.expiryDate || null : null,
        setExpiry: expiryChanged,
      });
    }
  }

  const found = Number.parseFloat(draft.foundAmount);
  if (!Number.isNaN(found) && found > 0 && foundUnitId) {
    items.push({
      entryId: null,
      amount: found,
      unitId: foundUnitId,
      reason: 'Correction',
      expiryDate: draft.foundExpiry || null,
      setExpiry: false,
    });
  }

  return items;
}
