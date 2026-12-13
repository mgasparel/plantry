import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/client';
import { takeStockApi, type TakeStockProductSearchHitDto } from '../../api/slice5';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';
import {
  buildLotAdjustments,
  buildPendingAddReplayBody,
  buildSaveItems,
  confirmRow,
  groupRowsByCategory,
  isLotDraftDirty,
  isRowDirty,
  mergeSheetUnitIntoRow,
  readyToSaveCount,
  reconcileSaveResults,
  removeSavedAdjustments,
  resolveConversionUnitRestore,
  rowStatus,
  saveStatusMessage,
  shouldShowMarkCounted,
  toggleRowCheck,
  type TakeStockLotPanelDraft,
  type TakeStockPendingAddPayload,
  type TakeStockRowState,
} from './takeStockLogic';
import { AdjusterSheet, QuickAddItemSheet } from './TakeStockWalkSheets';
import styles from './TakeStockPage.module.css';

export function TakeStockWalkPage() {
  const { locationId = '' } = useParams<{ locationId: string }>();
  return <LocationWalk key={locationId} locationId={locationId} />;
}

function LocationWalk({ locationId }: { locationId: string }) {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [rows, setRows] = useState<TakeStockRowState[]>([]);
  const [countedAgo, setCountedAgo] = useState<string>('Never counted');
  const [markedThisSession, setMarkedThisSession] = useState(false);
  const [lotDrafts, setLotDrafts] = useState<Record<string, TakeStockLotPanelDraft>>({});

  // Sheet state
  const [openRowId, setOpenRowId] = useState<string | null>(null);
  const [pendingAddRow, setPendingAddRow] = useState<TakeStockRowState | null>(null);
  const rowSnapshotRef = useRef<TakeStockRowState | null>(null);
  const lotSnapshotRef = useRef<TakeStockLotPanelDraft | undefined>(undefined);
  const [addSheetOpen, setAddSheetOpen] = useState(false);
  const [addError, setAddError] = useState<string | null>(null);
  const [conversionError, setConversionError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const initialized = useRef(false);

  const walkQuery = useQuery({
    queryKey: ['take-stock', 'walk', locationId],
    queryFn: () => takeStockApi.getWalk(locationId),
    enabled: Boolean(locationId),
    gcTime: 0,
  });

  useEffect(() => {
    // A background query refresh must not replace counts or lot edits in progress.
    if (!walkQuery.data || initialized.current) return;
    initialized.current = true;
    setCountedAgo(walkQuery.data.countedAgo);
    setRows(
      walkQuery.data.rows.map((r) => ({
        productId: r.productId,
        productName: r.productName,
        recorded: Number(r.recorded),
        recordedUnit: { unitId: r.unitId, code: r.unitCode },
        counted: Number(r.recorded),
        unitId: r.unitId,
        unitCode: r.unitCode,
        hasActiveStock: r.hasActiveStock,
        supportedUnits: r.supportedUnits.map((u) => ({ unitId: u.unitId, code: u.code })),
        categoryName: r.categoryName ?? null,
        categorySortOrder: Number(r.categorySortOrder),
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
      })),
    );
    setLotDrafts({});
    setMarkedThisSession(false);
  }, [walkQuery.data]);

  const dirtyLotProductIds = useMemo(() => {
    const set = new Set<string>();
    for (const [pid, draft] of Object.entries(lotDrafts)) {
      if (isLotDraftDirty(draft)) set.add(pid);
    }
    return set;
  }, [lotDrafts]);

  // A per-lot draft takes precedence over the scalar count for that product, including on retry.
  const dirtyRows = rows.filter((row) => isRowDirty(row) && !dirtyLotProductIds.has(row.productId));
  const readyCount = readyToSaveCount(dirtyRows.length, dirtyLotProductIds);
  const checkedCount = useMemo(
    () => rows.filter((r) => rowStatus(r) !== 'todo' || dirtyLotProductIds.has(r.productId)).length,
    [rows, dirtyLotProductIds],
  );
  const progressPercent = rows.length > 0 ? Math.round((checkedCount / rows.length) * 100) : 0;

  const mainRows = useMemo(() => rows.filter((r) => !r.isNewRow), [rows]);
  const addedRows = useMemo(() => rows.filter((r) => r.isNewRow), [rows]);
  const groupedMainRows = useMemo(() => groupRowsByCategory(mainRows), [mainRows]);

  const invalidateAfterMutation = useCallback(async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['take-stock', 'locations'] }),
      queryClient.invalidateQueries({ queryKey: ['pantry'] }),
      queryClient.invalidateQueries({ queryKey: ['today'] }),
      queryClient.invalidateQueries({ queryKey: ['tidy-up'] }),
      queryClient.invalidateQueries({ queryKey: ['shell-nav-status'] }),
    ]);
  }, [queryClient]);

  useEffect(() => {
    if (readyCount === 0 || saving) return;
    const onBeforeUnload = (e: BeforeUnloadEvent) => {
      e.preventDefault();
      e.returnValue = '';
    };
    window.addEventListener('beforeunload', onBeforeUnload);
    return () => window.removeEventListener('beforeunload', onBeforeUnload);
  }, [readyCount, saving]);

  const completeMutation = useMutation({
    mutationFn: () => takeStockApi.completeLocation(locationId),
    onSuccess: async (res) => {
      setCountedAgo(res.countedAgo);
      setMarkedThisSession(true);
      await invalidateAfterMutation();
      showToast(res.countedAgo);
    },
    onError: () => showToast('Could not mark location counted — try again.'),
  });

  const addItemMutation = useMutation({
    mutationFn: (payload: TakeStockPendingAddPayload & { conversionFactor?: number | null }) =>
      takeStockApi.addItem(locationId, payload),
    onSuccess: async (res) => {
      setAddSheetOpen(false);
      setAddError(null);
      setPendingAddRow(null);
      setConversionError(null);

      setRows((prev) => [
        ...prev,
        {
          productId: res.productId,
          productName: res.productName,
          recorded: Number(res.countedValue),
          recordedUnit: { unitId: res.unitId, code: res.unitCode },
          counted: Number(res.countedValue),
          unitId: res.unitId,
          unitCode: res.unitCode,
          hasActiveStock: Number(res.countedValue) > 0,
          supportedUnits: [{ unitId: res.unitId, code: res.unitCode }],
          categoryName: null,
          categorySortOrder: Number.MAX_SAFE_INTEGER,
          reason: 'Correction',
          expiryDate: '',
          confirmed: true,
          isNewRow: true,
          failed: false,
          failMsg: null,
          needsConversion: false,
          convFromUnitId: '',
          convFromCode: '',
          convToUnitId: '',
          convToCode: '',
          convFactor: '',
        },
      ]);
      await invalidateAfterMutation();
      showToast('Product and opening count saved.');
    },
    onError: (err, vars) => {
      if (err instanceof ApiError && err.errorCode === 'needs_conversion' && err.problem) {
        const fromUnitId = String(err.problem.fromUnitId ?? vars.countedUnitId);
        const fromUnitCode = String(err.problem.fromUnitCode ?? '?');
        const toUnitId = String(err.problem.toUnitId ?? vars.defaultUnitId);
        const toUnitCode = String(err.problem.toUnitCode ?? '?');
        setAddSheetOpen(false);
        setConversionError(null);
        setPendingAddRow({
          productId: '__pending-add__',
          productName: vars.name,
          recorded: 0,
          recordedUnit: { unitId: fromUnitId, code: fromUnitCode },
          counted: vars.countedValue,
          unitId: fromUnitId,
          unitCode: fromUnitCode,
          hasActiveStock: false,
          supportedUnits: [],
          categoryName: null,
          categorySortOrder: Number.MAX_SAFE_INTEGER,
          reason: 'Correction',
          expiryDate: vars.expiryDate ?? '',
          confirmed: false,
          isNewRow: true,
          failed: false,
          failMsg: null,
          needsConversion: true,
          convFromUnitId: fromUnitId,
          convFromCode: fromUnitCode,
          convToUnitId: toUnitId,
          convToCode: toUnitCode,
          convFactor: '',
          pendingAddPayload: {
            name: vars.name,
            defaultUnitId: vars.defaultUnitId,
            countedValue: vars.countedValue,
            countedUnitId: vars.countedUnitId,
            newGroupId: vars.newGroupId,
            newGroupName: vars.newGroupName,
            categoryId: vars.categoryId,
            defaultLocationId: vars.defaultLocationId,
            expiryDate: vars.expiryDate,
          },
        });
        return;
      }

      const msg = err instanceof ApiError ? err.detail ?? err.message : 'Could not add item.';
      if (pendingAddRow) setConversionError(msg);
      else setAddError(msg);
    },
  });

  const addConversionMutation = useMutation({
    mutationFn: (payload: { productId: string; fromUnitId: string; toUnitId: string; factor: number }) =>
      takeStockApi.addConversion(locationId, payload),
  });

  function openAdjuster(row: TakeStockRowState) {
    rowSnapshotRef.current = { ...row, supportedUnits: [...row.supportedUnits] };
    const existingDraft = lotDrafts[row.productId];
    lotSnapshotRef.current = existingDraft
      ? { ...existingDraft, lots: existingDraft.lots.map((l) => ({ ...l })) }
      : undefined;
    setConversionError(null);
    setOpenRowId(row.productId);
  }

  function handleAdjusterDone() {
    if (openRowId) {
      setRows((prev) => prev.map((r) => (r.productId === openRowId ? confirmRow(r) : r)));
    }
    setOpenRowId(null);
    rowSnapshotRef.current = null;
    lotSnapshotRef.current = undefined;
  }

  function handleAdjusterCancel() {
    if (pendingAddRow) {
      setPendingAddRow(null);
      setConversionError(null);
      return;
    }
    if (openRowId && rowSnapshotRef.current) {
      const snap = rowSnapshotRef.current;
      setRows((prev) => prev.map((r) => (r.productId === openRowId ? snap : r)));
      setLotDrafts((prev) => {
        const next = { ...prev };
        if (lotSnapshotRef.current) next[openRowId] = lotSnapshotRef.current;
        else delete next[openRowId];
        return next;
      });
    }
    setOpenRowId(null);
    rowSnapshotRef.current = null;
    lotSnapshotRef.current = undefined;
  }

  const handleLotDraftChange = useCallback((productId: string, next: TakeStockLotPanelDraft) => {
    setLotDrafts((prev) => ({ ...prev, [productId]: next }));
  }, []);

  function clearSavedLotBaselines(results: readonly { productId: string; isSuccess: boolean }[]) {
    const saved = results.filter((result) => result.isSuccess);
    for (const { productId } of saved) {
      queryClient.removeQueries({ queryKey: ['take-stock', 'lots', locationId, productId] });
    }
    setLotDrafts((prev) => {
      const next = { ...prev };
      for (const { productId } of saved) delete next[productId];
      return next;
    });
  }

  async function handleSaveAll() {
    if (saving || readyCount === 0) return;
    setSaving(true);
    let lotSaved = 0;
    let lotFailed = 0;
    let scalarSaved = 0;
    let latestCountedAgo: string | null = null;
    const changedProducts = new Set<string>();

    try {
      // 1. Flush dirty lot panels FIRST (plantry-vvqt invariant)
      for (const { productId, unitId } of rows) {
        if (!dirtyLotProductIds.has(productId)) continue;
        const draft = lotDrafts[productId];
        if (!draft) continue;
        const adjustments = buildLotAdjustments(draft, unitId);
        if (adjustments.length === 0) continue;

        try {
          const res = await takeStockApi.saveLots(locationId, productId, adjustments);
          const remaining = removeSavedAdjustments(draft, res.results);
          const failed = isLotDraftDirty(remaining);
          if (res.countedAgo) latestCountedAgo = res.countedAgo;

          if (res.results.some((result) => result.isSuccess)) {
            changedProducts.add(productId);
            queryClient.removeQueries({ queryKey: ['take-stock', 'lots', locationId, productId] });
            setLotDrafts((prev) => {
              const copy = { ...prev };
              if (failed) copy[productId] = remaining;
              else delete copy[productId];
              return copy;
            });
          }
          if (failed) lotFailed++;
          else lotSaved++;
          const error = res.results.find((result) => !result.isSuccess)?.error;
          setRows((prev) =>
            prev.map((r) =>
              r.productId === productId
                ? {
                    ...r,
                    counted: r.recorded,
                    unitId: failed ? r.unitId : r.recordedUnit.unitId,
                    unitCode: failed ? r.unitCode : r.recordedUnit.code,
                    confirmed: !failed,
                    failed,
                    failMsg: failed ? error ?? 'Retry lot edits' : null,
                  }
                : r,
            ),
          );
        } catch {
          lotFailed++;
        }
      }

      // Read back authoritative totals because lots can use different units.
      if (changedProducts.size > 0) {
        const refreshed = await walkQuery.refetch();
        if (refreshed.isSuccess) {
          const byId = new Map(refreshed.data.rows.map((row) => [row.productId, row]));
          setRows((prev) => prev.map((row) => {
            if (!changedProducts.has(row.productId)) return row;
            const current = byId.get(row.productId);
            const recorded = Number(current?.recorded ?? 0);
            const recordedUnit = current
              ? { unitId: current.unitId, code: current.unitCode }
              : row.recordedUnit;
            return {
              ...row,
              recorded,
              recordedUnit,
              counted: recorded,
              unitId: row.failed ? row.unitId : recordedUnit.unitId,
              unitCode: row.failed ? row.unitCode : recordedUnit.code,
              hasActiveStock: current?.hasActiveStock ?? false,
            };
          }));
        }
      }

      let scalarFailed = 0;
      let scalarNeedsConversion = 0;

      if (dirtyRows.length > 0) {
        const res = await takeStockApi.saveCounts(locationId, buildSaveItems(dirtyRows));
        const rec = reconcileSaveResults(dirtyRows, res.results);
        clearSavedLotBaselines(res.results);
        const updated = new Map(rec.rows.map((row) => [row.productId, row]));
        setRows((prev) => prev.map((row) => updated.get(row.productId) ?? row));
        scalarSaved = rec.saved;
        scalarFailed = rec.failed;
        scalarNeedsConversion = rec.needsConversion;
        if (res.countedAgo) latestCountedAgo = res.countedAgo;
      }

      const totalSaved = lotSaved + scalarSaved;
      const totalFailed = lotFailed + scalarFailed;
      if (scalarNeedsConversion > 0 && totalFailed === 0) {
        showToast(
          totalSaved > 0
            ? `${totalSaved} updated · ${scalarNeedsConversion} need a unit conversion`
            : `${scalarNeedsConversion} row needs a unit conversion`,
        );
      } else {
        showToast(saveStatusMessage({ ok: true, saved: totalSaved, failed: totalFailed }));
      }
    } catch (err) {
      const status = err instanceof ApiError ? err.status : 0;
      showToast(saveStatusMessage({ ok: false, status }));
    } finally {
      if (latestCountedAgo) {
        setCountedAgo(latestCountedAgo);
        setMarkedThisSession(true);
      }
      if (changedProducts.size > 0 || scalarSaved > 0) await invalidateAfterMutation();
      setSaving(false);
    }
  }

  async function handleSaveConversion(row: TakeStockRowState, factor: number) {
    setConversionError(null);
    if (row.pendingAddPayload) {
      const replay = buildPendingAddReplayBody(
        row as TakeStockRowState & { pendingAddPayload: TakeStockPendingAddPayload },
        factor,
      );
      addItemMutation.mutate(replay);
      return;
    }

    setSaving(true);
    try {
      await addConversionMutation.mutateAsync({
        productId: row.productId,
        fromUnitId: row.convFromUnitId,
        toUnitId: row.convToUnitId,
        factor,
      });

      const restoredUnitId = resolveConversionUnitRestore(row);
      const updatedRow: TakeStockRowState = {
        ...row,
        unitId: restoredUnitId ?? row.unitId,
        needsConversion: false,
        convFactor: '',
      };
      const res = await takeStockApi.saveCounts(locationId, buildSaveItems([updatedRow]));
      clearSavedLotBaselines(res.results);
      const rec = reconcileSaveResults(
        rows.map((r) => (r.productId === row.productId ? updatedRow : r)),
        res.results,
      );
      setRows(rec.rows);
      if (res.countedAgo) {
        setCountedAgo(res.countedAgo);
        setMarkedThisSession(true);
      }
      await invalidateAfterMutation();
      setOpenRowId(null);
      if (rec.saved === 1) showToast('Conversion saved & count recorded');
      else if (rec.needsConversion) showToast('Another conversion is needed to record this count.');
      else showToast('Conversion saved. Count failed — retry the highlighted row.');
    } catch (err) {
      setConversionError(err instanceof ApiError ? err.detail ?? err.message : 'Could not save conversion.');
    } finally {
      setSaving(false);
    }
  }

  function handlePickExisting(payload: {
    hit: TakeStockProductSearchHitDto;
    count: number;
    unitId: string;
    unitCode: string;
    expiryDate: string;
  }) {
    setAddSheetOpen(false);
    setAddError(null);

    const existing = rows.find((r) => r.productId === payload.hit.productId);
    if (existing) {
      setRows((prev) =>
        prev.map((r) =>
          r.productId === existing.productId
            ? mergeSheetUnitIntoRow(r, {
                addCount: payload.count,
                addUnitId: payload.unitId,
                addUnitCode: payload.unitCode,
                expiryDate: payload.expiryDate,
              })
            : r,
        ),
      );
      showToast('Updated — tap Save to record.');
      return;
    }

    setRows((prev) => [
      ...prev,
      {
        productId: payload.hit.productId,
        productName: payload.hit.name,
        recorded: 0,
        recordedUnit: { unitId: payload.unitId, code: payload.unitCode },
        counted: payload.count,
        unitId: payload.unitId,
        unitCode: payload.unitCode,
        hasActiveStock: false,
        supportedUnits: [{ unitId: payload.unitId, code: payload.unitCode }],
        categoryName: null,
        categorySortOrder: Number.MAX_SAFE_INTEGER,
        reason: 'Correction',
        expiryDate: payload.expiryDate,
        confirmed: true,
        isNewRow: true,
        failed: false,
        failMsg: null,
        needsConversion: false,
        convFromUnitId: '',
        convFromCode: '',
        convToUnitId: '',
        convToCode: '',
        convFactor: '',
      },
    ]);
    showToast('Added — tap Save to record.');
  }

  const activeSheetRow = pendingAddRow ?? rows.find((r) => r.productId === openRowId) ?? null;
  const walk = walkQuery.data;

  function renderWalkRow(row: TakeStockRowState) {
    const status = rowStatus(row);
    const hasDirtyLot = dirtyLotProductIds.has(row.productId);
    const delta = row.counted - row.recorded;

    return (
      <li key={row.productId} className={`${styles.walkRow} ${row.failed ? styles.walkRowFailed : ''}`}>
        <button
          type="button"
          className={`${styles.checkCircle} ${
            status === 'ok' ? styles.checkCircleOk : status === 'chg' || hasDirtyLot ? styles.checkCircleChg : ''
          }`}
          aria-label={`Confirm ${row.productName}`}
          disabled={saving}
          onClick={() => setRows((prev) => prev.map((r) => (r.productId === row.productId ? toggleRowCheck(r) : r)))}
        >
          {status === 'ok' ? '✓' : status === 'chg' || hasDirtyLot ? '•' : ''}
        </button>

        <button type="button" className={styles.walkRowBody} disabled={saving} onClick={() => openAdjuster(row)}>
          <div className={uiStyles.rowPrimary}>
            <span>{row.productName}</span>
            {row.needsConversion && <Badge tone="warning">Needs a conversion</Badge>}
            {hasDirtyLot && <Badge tone="info">Lot edits ready</Badge>}
            {status === 'ok' && !hasDirtyLot && <Badge tone="success">Confirmed</Badge>}
            {status === 'chg' && row.unitId === row.recordedUnit.unitId && (
              <Badge tone="accent">
                {delta > 0 ? `+${delta}` : delta} {row.unitCode}
              </Badge>
            )}
          </div>
          <div className={uiStyles.rowSecondary}>
            {status === 'chg'
              ? `Counted ${row.counted} ${row.unitCode} (was ${row.recorded} ${row.recordedUnit.code})`
              : `${row.recorded} ${row.recordedUnit.code} on record`}
          </div>
          {row.failed && row.failMsg && (
            <div className={uiStyles.rowSecondary} style={{ color: 'var(--color-danger)' }}>
              {row.failMsg}
            </div>
          )}
        </button>
      </li>
    );
  }

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/pantry/take-stock"
        backLabel="Locations"
        title={walk?.locationName ?? 'Take Stock'}
        subtitle={
          walk
            ? `${rows.length} ${rows.length === 1 ? 'product' : 'products'} here · ${countedAgo}`
            : undefined
        }
        actions={
          walk && (
            <>
              {shouldShowMarkCounted(readyCount, rows.length, markedThisSession) && (
                <button
                  type="button"
                  className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                  disabled={completeMutation.isPending}
                  onClick={() => completeMutation.mutate()}
                >
                  {completeMutation.isPending ? 'Marking…' : 'Mark counted'}
                </button>
              )}
              <button
                type="button"
                className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                disabled={saving}
                onClick={() => {
                  setAddError(null);
                  setAddSheetOpen(true);
                }}
              >
                + Add item
              </button>
            </>
          )
        }
      />

      {walkQuery.isError && (
        <div className={uiStyles.alertDanger} role="alert">
          Could not load this location&apos;s stock list.
        </div>
      )}

      {walk && rows.length > 0 && (
        <div className={styles.progressStrip}>
          <div className={styles.progressHeader}>
            <span>
              {checkedCount} of {rows.length} checked
            </span>
            <span>{progressPercent}%</span>
          </div>
          <div className={styles.meterTrack}>
            <div className={styles.meterFill} style={{ width: `${progressPercent}%` }} />
          </div>
        </div>
      )}

      {walk && rows.length === 0 && (
        <Card>
          <div className={uiStyles.emptyState}>
            <p className={uiStyles.emptyStateTitle}>Nothing on record in {walk.locationName}</p>
            <p className={uiStyles.emptyStateDesc}>
              Use “Add item” to record items you spot here during your walk.
            </p>
          </div>
        </Card>
      )}

      {groupedMainRows.length > 0 && (
        <Card flush>
          {groupedMainRows.map((group) => (
            <div key={group.name}>
              <div className={styles.groupHeader}>{group.name}</div>
              <ul className={uiStyles.rowList}>{group.items.map(renderWalkRow)}</ul>
            </div>
          ))}
        </Card>
      )}

      {addedRows.length > 0 && (
        <Card title="Added during walk" badge={<Badge tone="accent">{addedRows.length}</Badge>} flush>
          <ul className={uiStyles.rowList}>{addedRows.map(renderWalkRow)}</ul>
        </Card>
      )}

      {readyCount > 0 && (
        <div className={styles.stickySaveBar}>
          <span style={{ fontWeight: 600 }}>
            {readyCount} {readyCount === 1 ? 'change' : 'changes'} ready · {Math.max(0, rows.length - checkedCount)}{' '}
            unchecked
          </span>
          <button
            type="button"
            className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
            disabled={saving}
            onClick={() => void handleSaveAll()}
          >
            {saving ? 'Saving…' : 'Save'}
          </button>
        </div>
      )}

      <AdjusterSheet
        locationId={locationId}
        row={activeSheetRow}
        lotDraft={activeSheetRow ? lotDrafts[activeSheetRow.productId] : undefined}
        savingConversion={saving || addItemMutation.isPending}
        conversionError={conversionError}
        onChangeRow={(next) => {
          if (pendingAddRow) setPendingAddRow(next);
          else setRows((prev) => prev.map((r) => (r.productId === next.productId ? next : r)));
        }}
        onChangeLotDraft={handleLotDraftChange}
        onSaveConversion={(r, factor) => void handleSaveConversion(r, factor)}
        onDone={handleAdjusterDone}
        onCancel={handleAdjusterCancel}
      />

      {walk && (
        <QuickAddItemSheet
          open={addSheetOpen}
          walk={walk}
          submitting={addItemMutation.isPending}
          error={addError}
          onClose={() => setAddSheetOpen(false)}
          onPickExisting={handlePickExisting}
          onCreateNew={(payload) => addItemMutation.mutate(payload)}
        />
      )}
    </div>
  );
}
