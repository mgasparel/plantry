import { describe, expect, it } from 'vitest';
import {
  buildLotAdjustments,
  buildPendingAddReplayBody,
  buildSaveItems,
  groupRowsByCategory,
  isLotDraftDirty,
  mergeSheetUnitIntoRow,
  parseClampedCount,
  readyToSaveCount,
  reconcileSaveResults,
  removeSavedAdjustments,
  resolveConversionUnitRestore,
  rowStatus,
  saveStatusMessage,
  shouldShowMarkCounted,
  toggleRowCheck,
  type TakeStockLotPanelDraft,
  type TakeStockRowState,
} from './takeStockLogic';

function sampleRow(overrides: Partial<TakeStockRowState> = {}): TakeStockRowState {
  return {
    productId: 'p1',
    productName: 'Milk',
    recorded: 2,
    recordedUnit: { unitId: 'u-l', code: 'L' },
    counted: 2,
    unitId: 'u-l',
    unitCode: 'L',
    hasActiveStock: true,
    supportedUnits: [{ unitId: 'u-l', code: 'L' }],
    categoryName: 'Dairy',
    categorySortOrder: 1,
    reason: 'Correction',
    expiryDate: '',
    confirmed: false,
    isNewRow: false,
    failed: false,
    failMsg: null,
    needsConversion: false,
    convFromUnitId: '',
    convFromCode: '',
    convToUnitId: '',
    convToCode: '',
    convFactor: '',
    ...overrides,
  };
}

describe('takeStockLogic', () => {
  it('clamps parsed counts and falls back on NaN', () => {
    expect(parseClampedCount('3.5', 2)).toBe(3.5);
    expect(parseClampedCount(-4, 2)).toBe(0);
    expect(parseClampedCount('', 2)).toBe(2);
  });

  it('toggles row status and avoids zeroing newly added rows', () => {
    const todo = sampleRow();
    expect(rowStatus(todo)).toBe('todo');
    const ok = toggleRowCheck(todo);
    expect(rowStatus(ok)).toBe('ok');
    expect(rowStatus(toggleRowCheck(ok))).toBe('todo');

    const chg = sampleRow({ counted: 5 });
    const reset = toggleRowCheck(chg);
    expect(reset.counted).toBe(2);
    expect(reset.confirmed).toBe(true);

    const newRow = sampleRow({ recorded: 0, counted: 3, isNewRow: true });
    const checkedNew = toggleRowCheck(newRow);
    expect(checkedNew.counted).toBe(3);
    expect(checkedNew.confirmed).toBe(true);
  });

  it('groups rows by category sortOrder with Other last', () => {
    const grouped = groupRowsByCategory([
      sampleRow({ productId: '1', categoryName: null, categorySortOrder: 0 }),
      sampleRow({ productId: '2', categoryName: 'Produce', categorySortOrder: 2 }),
      sampleRow({ productId: '3', categoryName: 'Dairy', categorySortOrder: 1 }),
    ]);
    expect(grouped.map((g) => g.name)).toEqual(['Dairy', 'Produce', 'Other']);
  });

  it('omits expiryDate on decreases and includes on increases', () => {
    const items = buildSaveItems([
      sampleRow({ productId: 'up', recorded: 1, counted: 3, expiryDate: '2026-08-01' }),
      sampleRow({ productId: 'down', recorded: 3, counted: 1, expiryDate: '2026-08-01', reason: 'Consumed' }),
    ]);
    expect(items[0]?.expiryDate).toBe('2026-08-01');
    expect(items[1]?.expiryDate).toBeNull();
  });

  it('reconciles save results and distinguishes part-1 vs part-2 conversion restores', () => {
    const rows = [sampleRow({ productId: 'p1', counted: 4 }), sampleRow({ productId: 'p2', unitId: 'u-can', counted: 2 })];
    const outcome = reconcileSaveResults(rows, [
      { productId: 'p1', isSuccess: true },
      {
        productId: 'p2',
        isSuccess: false,
        needsConversion: true,
        fromUnitId: 'u-can',
        fromUnitCode: 'can',
        toUnitId: 'u-g',
        toUnitCode: 'g',
      },
    ]);
    expect(outcome.saved).toBe(1);
    expect(outcome.needsConversion).toBe(1);
    expect(outcome.rows[0]?.recorded).toBe(4);
    expect(outcome.rows[0]?.confirmed).toBe(true);
    expect(resolveConversionUnitRestore(outcome.rows[1]!)).toBe('u-can');
    expect(
      resolveConversionUnitRestore({ unitId: 'u-g', convFromUnitId: 'u-can', convToUnitId: 'u-g' }),
    ).toBeNull();
  });

  it('merges sheet unit into existing row and replays live pending-add counts', () => {
    const merged = mergeSheetUnitIntoRow(sampleRow(), {
      addCount: '6',
      addUnitId: 'u-pack',
      addUnitCode: 'pack',
      expiryDate: '2026-09-01',
    });
    expect(merged.counted).toBe(6);
    expect(merged.unitId).toBe('u-pack');
    expect(merged.supportedUnits.some((u) => u.unitId === 'u-pack')).toBe(true);

    const pending = sampleRow({
      counted: 4,
      unitId: 'u-box',
      pendingAddPayload: {
        name: 'Oats',
        defaultUnitId: 'u-g',
        countedValue: 2,
        countedUnitId: 'u-pack',
        newGroupId: null,
        newGroupName: null,
        categoryId: null,
        defaultLocationId: 'loc-pantry',
        expiryDate: null,
      },
    }) as TakeStockRowState & { pendingAddPayload: NonNullable<TakeStockRowState['pendingAddPayload']> };
    const replay = buildPendingAddReplayBody(pending, 500);
    expect(replay.countedValue).toBe(4);
    expect(replay.countedUnitId).toBe('u-box');
    expect(replay.defaultLocationId).toBe('loc-pantry');
    expect(replay.conversionFactor).toBe(500);
  });

  it('builds lot adjustments including expiry-only edits and found stock', () => {
    const draft: TakeStockLotPanelDraft = {
      loaded: true,
      lots: [
        {
          entryId: 'e1',
          originalQuantity: 2,
          amount: 2,
          unitId: 'u-l',
          unitCode: 'L',
          originalExpiry: '2026-07-10',
          expiryDate: '2026-07-15',
          reason: 'Correction',
          isOpen: false,
        },
        {
          entryId: 'e2',
          originalQuantity: 3,
          amount: 1,
          unitId: 'u-l',
          unitCode: 'L',
          originalExpiry: '',
          expiryDate: '',
          reason: 'Discarded',
          isOpen: false,
        },
      ],
      foundAmount: '1',
      foundExpiry: '2026-08-01',
    };
    expect(isLotDraftDirty(draft)).toBe(true);
    expect(buildLotAdjustments(draft, 'u-l')).toEqual([
      { entryId: 'e1', amount: 0, unitId: 'u-l', reason: 'Correction', expiryDate: '2026-07-15', setExpiry: true },
      { entryId: 'e2', amount: 2, unitId: 'u-l', reason: 'Discarded', expiryDate: null, setExpiry: false },
      { entryId: null, amount: 1, unitId: 'u-l', reason: 'Correction', expiryDate: '2026-08-01', setExpiry: false },
    ]);
    const retry = removeSavedAdjustments(draft, [
      { entryId: 'e1', isSuccess: false },
      { entryId: 'e2', isSuccess: true },
      { entryId: null, isSuccess: true },
    ]);
    expect(buildLotAdjustments(retry, 'u-l')).toEqual([
      { entryId: 'e1', amount: 0, unitId: 'u-l', reason: 'Correction', expiryDate: '2026-07-15', setExpiry: true },
    ]);
    expect(readyToSaveCount(0, new Set(['p1']))).toBe(1);
    expect(shouldShowMarkCounted(0, 2, false)).toBe(true);
    expect(saveStatusMessage({ ok: true, saved: 2, failed: 1 })).toBe('2 saved, 1 failed — retry the highlighted rows');
  });
});
