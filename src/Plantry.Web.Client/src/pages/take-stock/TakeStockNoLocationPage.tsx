import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { takeStockApi } from '../../api/slice5';
import { Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';
import { parseClampedCount } from './takeStockLogic';
import styles from './TakeStockPage.module.css';

interface NoLocRowState {
  productId: string;
  productName: string;
  recorded: number;
  counted: number;
  unitCode: string;
  unitId: string;
  locationId: string;
  failed: boolean;
  failMsg: string | null;
}

export function TakeStockNoLocationPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();
  const [rows, setRows] = useState<NoLocRowState[]>([]);
  const initialized = useRef(false);

  const query = useQuery({
    queryKey: ['take-stock', 'no-location'],
    queryFn: () => takeStockApi.getNoLocation(),
    gcTime: 0,
  });

  useEffect(() => {
    if (!query.data || initialized.current) return;
    initialized.current = true;
    setRows(
      query.data.rows.map((r) => ({
        productId: r.productId,
        productName: r.productName,
        recorded: Number(r.recordedQuantity),
        counted: Number(r.recordedQuantity),
        unitCode: r.displayUnitCode,
        unitId: r.displayUnitId,
        locationId: '',
        failed: false,
        failMsg: null,
      })),
    );
  }, [query.data]);

  const dirtyRows = rows.filter((r) => r.locationId !== '');

  const saveMutation = useMutation({
    mutationFn: () =>
      takeStockApi.saveNoLocation(
        dirtyRows.map((r) => ({
          productId: r.productId,
          locationId: r.locationId,
          countedValue: r.counted,
          countedUnitId: r.unitId,
        })),
      ),
    onSuccess: async (res) => {
      const byId = new Map(res.results.map((r) => [r.productId, r]));
      const saved = res.results.filter((result) => result.isSuccess).length;
      const failed = res.results.length - saved;
      setRows((prev) =>
        prev
          .filter((r) => !byId.get(r.productId)?.isSuccess)
          .map((r) => {
            const hit = byId.get(r.productId);
            if (hit && !hit.isSuccess) {
              return { ...r, failed: true, failMsg: hit.error ?? 'Failed to file item.' };
            }
            return r;
          }),
      );

      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ['take-stock', 'locations'] }),
        queryClient.invalidateQueries({ queryKey: ['pantry'] }),
        queryClient.invalidateQueries({ queryKey: ['today'] }),
      ]);

      if (failed === 0) {
        showToast(saved === 1 ? 'Filed 1 item' : `Filed ${saved} items`);
      } else if (saved === 0) {
        showToast('Could not file selected items — retry the highlighted rows');
      } else {
        showToast(`${saved} filed, ${failed} failed — retry the highlighted rows`);
      }
    },
    onError: () => showToast('Could not file selected items. Please try again.'),
  });

  useEffect(() => {
    if (dirtyRows.length === 0 || saveMutation.isPending) return;
    const onBeforeUnload = (e: BeforeUnloadEvent) => {
      e.preventDefault();
      e.returnValue = '';
    };
    window.addEventListener('beforeunload', onBeforeUnload);
    return () => window.removeEventListener('beforeunload', onBeforeUnload);
  }, [dirtyRows.length, saveMutation.isPending]);

  function updateRow(productId: string, updater: (r: NoLocRowState) => NoLocRowState) {
    setRows((prev) => prev.map((r) => (r.productId === productId ? updater(r) : r)));
  }

  const locations = query.data?.locations ?? [];

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/pantry/take-stock"
        backLabel="Locations"
        title="No location"
        subtitle="Tracked products that need filing into a default storage spot."
      />

      {query.isError && (
        <div className={uiStyles.alertDanger} role="alert">
          Could not load unfiled products.
        </div>
      )}

      {query.data && rows.length === 0 && (
        <Card>
          <div className={uiStyles.emptyState}>
            <p className={uiStyles.emptyStateTitle}>Everything&apos;s filed</p>
            <p className={uiStyles.emptyStateDesc}>
              Every tracked product now has a storage location or active stock on record.
            </p>
          </div>
        </Card>
      )}

      {rows.length > 0 && (
        <Card flush>
          <ul className={uiStyles.rowList}>
            {rows.map((row) => (
              <li
                key={row.productId}
                className={`${uiStyles.rowItem} ${row.failed ? styles.walkRowFailed : ''}`}
              >
                <div className={uiStyles.rowMain}>
                  <span className={uiStyles.rowPrimary}>{row.productName}</span>
                  <span className={uiStyles.rowSecondary}>
                    Plantry has {row.recorded} {row.unitCode} on record
                  </span>
                  {row.locationId === '' && (
                    <span className={uiStyles.rowSecondary}>
                      Choose a location before this can be filed
                    </span>
                  )}
                  {row.failed && row.failMsg && (
                    <span className={uiStyles.rowSecondary} style={{ color: 'var(--color-danger)' }}>
                      {row.failMsg}
                    </span>
                  )}
                </div>

                <div className={uiStyles.rowTrailing}>
                  <select
                    className={uiStyles.select}
                    aria-label={`Location for ${row.productName}`}
                    disabled={saveMutation.isPending}
                    value={row.locationId}
                    onChange={(e) =>
                      updateRow(row.productId, (r) => ({
                        ...r,
                        locationId: e.target.value,
                        failed: false,
                        failMsg: null,
                      }))
                    }
                  >
                    <option value="">Choose location…</option>
                    {locations.map((loc) => (
                      <option key={loc.id} value={loc.id}>
                        {loc.name}
                      </option>
                    ))}
                  </select>

                  <div style={{ display: 'inline-flex', alignItems: 'center', gap: 4 }}>
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                      aria-label={`Decrease count for ${row.productName}`}
                      disabled={saveMutation.isPending}
                      onClick={() =>
                        updateRow(row.productId, (r) => ({
                          ...r,
                          counted: Math.max(0, r.counted - 1),
                        }))
                      }
                    >
                      −
                    </button>
                    <input
                      type="number"
                      step="any"
                      min="0"
                      className={uiStyles.input}
                      style={{ width: 72, textAlign: 'center' }}
                      aria-label={`Count for ${row.productName}`}
                      disabled={saveMutation.isPending}
                      value={row.counted}
                      onChange={(e) =>
                        updateRow(row.productId, (r) => ({
                          ...r,
                          counted: parseClampedCount(e.target.value, r.recorded),
                        }))
                      }
                    />
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                      aria-label={`Increase count for ${row.productName}`}
                      disabled={saveMutation.isPending}
                      onClick={() =>
                        updateRow(row.productId, (r) => ({
                          ...r,
                          counted: r.counted + 1,
                        }))
                      }
                    >
                      +
                    </button>
                    <span className={uiStyles.rowSecondary}>{row.unitCode}</span>
                  </div>
                </div>
              </li>
            ))}
          </ul>
        </Card>
      )}

      {dirtyRows.length > 0 && (
        <div className={styles.stickySaveBar}>
          <span style={{ fontWeight: 600 }}>
            {dirtyRows.length} {dirtyRows.length === 1 ? 'item' : 'items'} to file
          </span>
          <button
            type="button"
            className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
            disabled={saveMutation.isPending}
            onClick={() => saveMutation.mutate()}
          >
            {saveMutation.isPending ? 'Filing…' : 'File'}
          </button>
        </div>
      )}
    </div>
  );
}
