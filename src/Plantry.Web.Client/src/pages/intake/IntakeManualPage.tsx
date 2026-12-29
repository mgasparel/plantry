import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router-dom';
import { ApiError } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import { intakeApi, refreshIntake } from '../../api/slice6';
import { Card, PageHeader, Sheet, uiStyles as ui } from '../../components/ui/Primitives';
import { Alert, LoadState, money, primary, secondary, ghost } from './IntakeCommon';
import { complete, LineFields, PortionSummary, StoreField, type StoreSelection } from './IntakeFields';
import { draftFor, type Draft } from './intakeReviewLogic';
import styles from './Intake.module.css';

// UUIDv7 uses the first 48 bits for Unix milliseconds and the remaining
// random bits for identity, with the version and RFC variant bits reserved.
function newSessionId() {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  const view = new DataView(bytes.buffer);
  const now = Date.now();
  view.setUint16(0, Math.floor(now / 0x100000000));
  view.setUint32(2, now);
  bytes[6] = (bytes[6]! & 0x0f) | 0x70;
  bytes[8] = (bytes[8]! & 0x3f) | 0x80;
  const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
  return [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20), hex.slice(20)].join('-');
}

type SubmittedPurchase = Omit<Parameters<typeof intakeApi.log>[0], 'lines'> & { lines: Draft[] };

function readSubmission(key: string): SubmittedPurchase | undefined {
  try {
    const raw = window.sessionStorage.getItem(key);
    if (!raw) return;
    const saved = JSON.parse(raw) as SubmittedPurchase;
    if (typeof saved.sessionId === 'string' && typeof saved.purchaseDate === 'string' &&
        typeof saved.merchantText === 'string' && Array.isArray(saved.lines) && saved.lines.length &&
        saved.lines.every(line => line && typeof line.unitId === 'string' && typeof line.locationId === 'string'))
      return saved;
  } catch {
    // Storage may be unavailable. The current form can still retry in memory.
  }
}

function storeSubmission(key: string, request?: SubmittedPurchase) {
  try {
    if (request) window.sessionStorage.setItem(key, JSON.stringify(request));
    else window.sessionStorage.removeItem(key);
  } catch {
    // Storage may be unavailable. The current form can still retry in memory.
  }
}

export function IntakeManualPage() {
  const { session } = useAuth();
  const [purchase, setPurchase] = useState(0);
  if (!session?.authenticated || !session.household?.id || !session.user?.id) return null;
  const key = 'intake:manual:' + session.household.id + ':' + session.user.id;
  return <ManualPurchaseForm key={key + ':' + purchase} storageKey={key} onNew={() => setPurchase(purchase + 1)} />;
}

function ManualPurchaseForm({ storageKey, onNew }: { storageKey: string; onNew: () => void }) {
  const client = useQueryClient();
  const navigate = useNavigate();
  const { data, error } = useQuery({ queryKey: ['intake', 'options'], queryFn: intakeApi.options });
  const [submitted, setSubmitted] = useState(() => readSubmission(storageKey));
  const [sessionId] = useState(() => submitted?.sessionId ?? newSessionId());
  const [store, setStore] = useState<StoreSelection>({
    merchantText: submitted?.merchantText ?? '', selectedStoreId: submitted?.selectedStoreId ?? null,
  });
  const [date, setDate] = useState(submitted?.purchaseDate);
  const [rows, setRows] = useState<Draft[]>(submitted?.lines ?? []);
  const [edit, setEdit] = useState<{ index: number; draft: Draft } | null>(null);
  const log = useMutation({
    mutationFn: intakeApi.log,
    onError: (error) => {
      // A saved review can still commit on retry. Only a definite rejection
      // before staging allows the same session ID to carry corrected inputs.
      if (error instanceof ApiError && (error.status === 400 || error.status === 422) &&
          error.errorCode && !error.problem?.sessionStatus && error.errorCode !== 'commit_failed') {
        storeSubmission(storageKey);
        setSubmitted(undefined);
      }
    },
    onSuccess: ({ sessionId }) => {
      storeSubmission(storageKey);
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
          if (log.isPending || !rows.length) return;
          const request = submitted ?? { sessionId, ...store, purchaseDate: date ?? data.today, lines: rows };
          storeSubmission(storageKey, request);
          setSubmitted(request);
          setDate(request.purchaseDate);
          log.mutate(request);
        }}
      >
        <fieldset disabled={!!submitted} className={styles.stack}>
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
              const unit = ref.units.find((u) => u.id === row.unitId)?.code;
              return (
                <div key={index} className={styles.row}>
                  <button
                    type="button"
                    className={styles.line}
                    onClick={() => setEdit({ index, draft: row })}
                  >
                    <strong>{name}</strong>
                    <span>{row.quantity} {unit}</span>
                    {row.breakdown?.portions ? (
                      <PortionSummary portions={row.breakdown.portions} locations={ref.locations} unit={unit} />
                    ) : (
                      <span>{ref.locations.find((l) => l.id === row.locationId)?.name}
                        {row.expiryDate && ' · Expires ' + row.expiryDate}
                      </span>
                    )}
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
        </fieldset>
        <Alert error={log.error} />
        {submitted && !log.isPending && (
          <p role="status">Retry this purchase to check whether it was saved.</p>
        )}
        <div className={styles.bar}>
          <strong>
            {rows.length} items ·{' '}
            {money(
              rows.reduce((sum, r) => sum + Number(r.price), 0),
              data.currencySymbol,
            )}
          </strong>
          {submitted && !log.isPending && (
            <button type="button" className={secondary} onClick={() => {
              if (!window.confirm('Start a new purchase? The previous purchase may already have been saved.')) return;
              storeSubmission(storageKey);
              onNew();
            }}>Start new purchase</button>
          )}
          <button disabled={!rows.length || log.isPending} className={primary}>
            {log.isPending ? 'Saving…' : submitted ? 'Retry purchase' : 'Log purchase'}
          </button>
        </div>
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
