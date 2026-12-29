import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router-dom';
import { intakeApi, refreshIntake } from '../../api/slice6';
import { Card, PageHeader, Sheet, uiStyles as ui } from '../../components/ui/Primitives';
import { Alert, LoadState, money, primary, secondary, ghost } from './IntakeCommon';
import { complete, LineFields, StoreField, type StoreSelection } from './IntakeFields';
import { draftFor, type Draft } from './intakeReviewLogic';
import styles from './Intake.module.css';

export function IntakeManualPage() {
  const client = useQueryClient();
  const navigate = useNavigate();
  const { data, error } = useQuery({ queryKey: ['intake', 'options'], queryFn: intakeApi.options });
  const [sessionId] = useState(() => crypto.randomUUID());
  const [store, setStore] = useState<StoreSelection>({ merchantText: '', selectedStoreId: null });
  const [date, setDate] = useState<string>();
  const [rows, setRows] = useState<Draft[]>([]);
  const [edit, setEdit] = useState<{ index: number; draft: Draft } | null>(null);
  const log = useMutation({
    mutationFn: intakeApi.log,
    onSuccess: ({ sessionId }) => {
      refreshIntake(client);
      navigate('/intake/session/' + sessionId, { replace: true });
    },
  });
  if (!data) return <LoadState error={error} />;
  const ref = data.reference;
  return (
    <div className={ui.page}>
      <PageHeader backTo="/intake/upload" backLabel="Scan receipt" title="Enter a purchase" />
      <form
        className={styles.stack}
        onSubmit={(event) => {
          event.preventDefault();
          if (!log.isPending && rows.length)
            log.mutate({ sessionId, ...store, purchaseDate: date ?? data.today, lines: rows });
        }}
      >
        <fieldset disabled={log.isPending} className={styles.stack}>
          <Card>
            <div className={styles.grid}>
              <StoreField stores={ref.stores} value={store} onChange={setStore} />
              <label className={ui.field}>
                Purchase date
                <input
                  type="date"
                  className={ui.input}
                  required
                  value={date ?? data.today}
                  onChange={(e) => setDate(e.target.value)}
                />
              </label>
            </div>
          </Card>
          <Card
            title="Items"
            headerActions={
              <button
                className={secondary}
                type="button"
                onClick={() => setEdit({ index: rows.length, draft: draftFor() })}
              >
                + Add line
              </button>
            }
          >
            {!rows.length && (
              <p className={ui.hint}>Add the items you bought. Prices are optional.</p>
            )}
            {rows.map((row, index) => {
              const name =
                row.newProductName ?? ref.products.find((p) => p.id === row.productId)?.name;
              return (
                <div key={index} className={styles.row}>
                  <button
                    type="button"
                    className={styles.line}
                    onClick={() => setEdit({ index, draft: row })}
                  >
                    <strong>{name}</strong>
                    <span>
                      {row.quantity} {ref.units.find((u) => u.id === row.unitId)?.code} ·{' '}
                      {row.breakdown?.portions?.map((portion) =>
                        ref.locations.find((l) => l.id === portion.locationId)?.name).join(', ') ??
                        ref.locations.find((l) => l.id === row.locationId)?.name}
                    </span>
                    <span>{money(row.price, data.currencySymbol)}</span>
                  </button>
                  <button
                    className={ghost}
                    type="button"
                    aria-label={'Remove ' + name}
                    onClick={() => setRows(rows.filter((_, i) => i !== index))}
                  >
                    ×
                  </button>
                </div>
              );
            })}
          </Card>
          <Alert error={log.error} />
          <div className={styles.bar}>
            <strong>
              {rows.length} items ·{' '}
              {money(
                rows.reduce((sum, r) => sum + Number(r.price), 0),
                data.currencySymbol,
              )}
            </strong>
            <button disabled={!rows.length} className={primary}>
              {log.isPending ? 'Saving…' : 'Log purchase'}
            </button>
          </div>
        </fieldset>
      </form>
      {edit && (
        <Sheet
          open
          title={edit.index === rows.length ? 'Add line' : 'Edit line'}
          onClose={() => setEdit(null)}
        >
          <form
            className={styles.stack}
            onSubmit={(e) => {
              e.preventDefault();
              if (!complete(edit.draft)) return;
              const next = rows.slice();
              next[edit.index] = edit.draft;
              setRows(next);
              setEdit(null);
            }}
          >
            <LineFields
              options={ref}
              draft={edit.draft}
              onChange={(draft) => setEdit({ ...edit, draft })}
            />
            <button className={primary} disabled={!complete(edit.draft)}>
              Save line
            </button>
          </form>
        </Sheet>
      )}
    </div>
  );
}
