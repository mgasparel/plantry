import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate, useParams } from 'react-router-dom';
import { intakeApi, refreshIntake, type Review, type ReviewRow } from '../../api/slice6';
import { Badge, Card, PageHeader, Sheet, uiStyles as ui } from '../../components/ui/Primitives';
import {
  applyBack,
  applySkip,
  buildDeckOrder,
  reconcileSkipStack,
  swipeVerb,
  cardTransform,
  stampOpacity,
} from '../deals/dealDeckLogic';
import { Alert, LoadState, money, primary, secondary, ghost } from './IntakeCommon';
import { complete, LineFields, PortionSummary, StoreField, type StoreSelection } from './IntakeFields';
import { approvedSizeFor, differsFromBaseline, draftFor, priceFor, rebaseDraft, section, selectNewProduct,
  selectProduct, sumPrices, type Draft } from './intakeReviewLogic';
import styles from './Intake.module.css';

type Transition = 'dismiss' | 'restore' | 'reopen';
type Action =
  | { kind: 'save'; lineId: string; draft: Draft }
  | { kind: 'transition'; lineId: string; action: Transition }
  | { kind: 'bulk'; ids: string[] }
  | { kind: 'header'; store: StoreSelection; date: string; time: string }
  | { kind: 'commit' | 'discard' };

export function IntakeReviewPage() {
  const { sessionId = '' } = useParams();
  const { data, error } = useQuery({
    queryKey: ['intake', 'review', sessionId],
    queryFn: () => intakeApi.review(sessionId),
    retry: false,
  });
  if (!data) return <LoadState error={error} sessionId={sessionId} />;
  return <ReviewWorkspace key={sessionId} data={data} />;
}

function HeaderEditor({
  data,
  busy,
  onSubmit,
  onClose,
  error,
}: {
  data: Review;
  busy: boolean;
  onSubmit: (action: Action) => void;
  onClose: () => void;
  error: Error | null;
}) {
  const [store, setStore] = useState<StoreSelection>({
    merchantText:
      data.stores.find((s) => s.id === data.selectedStoreId)?.name ?? data.merchantTextRaw ?? '',
    selectedStoreId: data.selectedStoreId,
  });
  const [date, setDate] = useState(data.purchaseDateRaw ?? '');
  const [time, setTime] = useState(data.purchaseTimeRaw ?? '');
  return (
    <Sheet open title="Edit receipt" onClose={onClose}>
      <form
        className={styles.stack}
        onSubmit={(e) => {
          e.preventDefault();
          onSubmit({ kind: 'header', store, date, time });
        }}
      >
        {data.originalMerchantText && data.originalMerchantText !== data.merchantTextRaw && (
          <p className={ui.hint}>Printed merchant {data.originalMerchantText}</p>
        )}
        <StoreField stores={data.stores} value={store} onChange={setStore} />
        <label className={ui.field}>
          Purchase date
          <input
            type="date"
            className={ui.input}
            value={date}
            onChange={(e) => setDate(e.target.value)}
          />
        </label>
        <label className={ui.field}>
          Purchase time
          <input
            type="time"
            className={ui.input}
            value={time}
            onChange={(e) => setTime(e.target.value)}
          />
        </label>
        <Alert error={error} />
        <button className={primary} disabled={busy}>
          Save header
        </button>
      </form>
    </Sheet>
  );
}

function LineSummary({ row, data }: { row: ReviewRow; data: Review }) {
  const { line, prefill } = row;
  const unit = data.units.find((u) => u.id === prefill.unitId);
  const delta = Number(line.priceDeltaPercent);
  const pct = Math.round(Math.abs(delta) * 100);
  return (
    <span className={styles.summary}>
      <strong>{line.newProductName || prefill.productName || line.receiptText}</strong>
      <span>
        {row.estimate && !row.quantityEntered && Number(row.estimate.eachCount) === Number(prefill.quantity) && '≈ '}
        {prefill.quantity} {unit?.code} ·{' '}
        {money(line.price ?? line.suggestedPrice, data.currencySymbol)}
      </span>
      {row.storeItemApproved !== false && ['ApprovedPair', 'ApprovedDescription'].includes(row.itemSource ?? '') && (
        <span>Approved at this store</span>
      )}
      {row.pack && !row.pack.cleared && (row.approvedPerCase ?? row.pack.unitsPerCase) != null && (
        <span>{row.observedCases} × {row.approvedPerCase ?? row.pack.unitsPerCase} = {prefill.quantity} {unit?.code}
          {row.approvedPerCase == null && ' · From your purchases'}</span>
      )}
      {row.breakdown?.portions && (
        <PortionSummary portions={row.breakdown.portions} locations={data.locations} unit={unit?.code} />
      )}
      {!row.quantityEntered && row.estimate?.source === 'PurchaseHistory' && (
        <span>Based on {row.estimate.purchases} {row.estimate.purchases === 1 ? 'purchase' : 'purchases'}</span>
      )}
      {!row.quantityEntered && row.estimate?.source === 'ConfirmedConversion' && <span>Confirmed conversion</span>}
      {!row.breakdown?.portions && line.expiryDate && <span>Expires {line.expiryDate}</span>}
      {pct > 0 && (
        <Badge tone={delta < 0 ? 'success' : 'warning'}>
          {delta < 0 ? '▼' : '▲'} {pct}% vs last time
        </Badge>
      )}
      {line.dealHit && <Badge tone="success">You got the deal</Badge>}
    </span>
  );
}

function ReviewWorkspace({ data }: { data: Review }) {
  const id = data.sessionId;
  const navigate = useNavigate();
  const client = useQueryClient();
  const [header, setHeader] = useState(false);
  const [drawer, setDrawer] = useState<string>();
  const [drafts, setDrafts] = useState<Record<string, Draft>>({});
  const previousReview = useRef(data);
  const previewRevision = useRef(0);
  const [demoted, setDemoted] = useState<string[]>([]);
  const [deck, setDeck] = useState<{ order: string[]; skipStack: string[] }>({
    order: [],
    skipStack: [],
  });
  const [undo, setUndo] = useState<{ lineId: string; action: Transition }>();
  const [dx, setDx] = useState(0);
  const drag = useRef<number | null>(null);
  const form = useRef<HTMLFormElement>(null);
  const card = useRef<HTMLDivElement>(null);
  const pools: {
    needs: ReviewRow[];
    sure: ReviewRow[];
    confirmed: ReviewRow[];
    skipped: ReviewRow[];
  } = { needs: [], sure: [], confirmed: [], skipped: [] };
  const sectionFor = (row: ReviewRow) =>
    section(row, demoted.includes(row.line.lineId), drafts[row.line.lineId]);
  for (const row of data.lines) pools[sectionFor(row)].push(row);
  const { needs, sure, confirmed, skipped } = pools;
  const order = buildDeckOrder(
    needs.map((row) => row.line.lineId),
    deck.order,
  );
  const stack = reconcileSkipStack(deck.skipStack, order);
  const active = needs.find((r) => r.line.lineId === order[0]);
  const editing = confirmed.find((row) => row.line.lineId === drawer);
  const pending = needs.length + sure.length;
  const value = sumPrices(confirmed);
  const undecided = sumPrices([...sure, ...needs], drafts);
  const fees = sumPrices(skipped);
  const reconciled =
    data.total != null &&
    Math.abs(value + undecided + fees + Number(data.tax) - Number(data.total)) < 0.01;
  const fmt = (price: number | string | null) => money(price, data.currencySymbol);

  const mutation = useMutation({
    mutationFn: async (action: Action) => {
      switch (action.kind) {
        case 'save':
          const { estimate, quantityBaseline, pack, needsReview, edited, priorEdits, format,
            previewPending, previewError, ...edit } = action.draft;
          const row = data.lines.find(line => line.line.lineId === action.lineId);
          const savedSize = edit.createNew && !edit.stagedProductId && row?.observedCases != null
            ? approvedSizeFor(row, action.draft) : null;
          const submittedFormat = format ?? (savedSize != null ? { unitsPerCase: Number(savedSize) } : undefined);
          await intakeApi.save(id, action.lineId, {
            ...edit, ...(submittedFormat ? { format: submittedFormat } : {}), reviewToken: data.reviewToken,
            quantity: edit.quantity === '' ? null : edit.quantity,
            locationId: edit.locationId || null,
          });
          break;
        case 'transition':
          await intakeApi.transition(id, action.lineId, action.action, data.reviewToken);
          break;
        case 'header':
          await intakeApi.header(id, {
            ...action.store,
            reviewToken: data.reviewToken,
            purchaseDate: action.date || null,
            purchaseTime: action.time || null,
          });
          break;
        case 'bulk':
          await intakeApi.bulk(id, action.ids, data.reviewToken);
          break;
        case 'discard':
          await intakeApi.discard(id, data.reviewToken);
          break;
        case 'commit':
          client.setQueryData(['intake', 'summary', id], await intakeApi.commit(id, data.reviewToken));
          break;
      }
    },
    onSuccess: async (_, action) => {
      if (action.kind === 'commit' || action.kind === 'discard') {
        refreshIntake(client);
        navigate(action.kind === 'commit' ? '/intake/done/' + id : '/intake/upload', {
          replace: true,
        });
        return;
      }
      if (action.kind === 'header') {
        previewRevision.current++;
        setHeader(false);
      }
      if (action.kind === 'save' || action.kind === 'transition') {
        setDrafts((prev) => {
          const copy = { ...prev };
          delete copy[action.lineId];
          return copy;
        });
        setDrawer(undefined);
        if (action.kind === 'transition' && action.action !== 'dismiss') {
          setDemoted((prev) => [...prev, action.lineId]);
          setDeck({
            order: [action.lineId, ...order.filter((i) => i !== action.lineId)],
            skipStack: stack,
          });
        }
        const reversible =
          action.kind === 'transition'
            ? action.action === 'dismiss'
            : needs.some((row) => row.line.lineId === action.lineId);
        setUndo(
          reversible && !(action.kind === 'save' && action.draft.pack && !action.draft.quantity)
            ? { lineId: action.lineId, action: action.kind === 'save' ? 'reopen' : 'restore' }
            : undefined,
        );
      } else setUndo(undefined);
      // Reload server prefills and all deal previews. Keep unsaved drafts on other cards.
      await client.invalidateQueries({ queryKey: ['intake', 'review', id] });
    },
  });
  const busy = mutation.isPending;
  const send = (action: Action) => {
    if (!busy) mutation.mutate(action);
  };
  const transition = (lineId: string, action: Transition) =>
    send({ kind: 'transition', lineId, action });
  const draft = (row: ReviewRow) => drafts[row.line.lineId] ?? draftFor(row);
  const preview = useMutation({
    mutationFn: ({ lineId, productId, size }: {
      lineId: string; productId: string; size?: number | null; revision: number;
    }) => intakeApi.countPreview(id, lineId, productId, size, data.reviewToken),
    onSuccess: (result, { lineId, productId, size, revision }) => {
      if (revision !== previewRevision.current) return;
      setDrafts((prev) => {
        const current = prev[lineId];
        if (!current || current.productId !== productId || current.format?.unitsPerCase !== size) return prev;
        const quantityBaseline = { quantity: result.quantity ?? '', unitId: result.unitId };
        const next = {
          ...current,
          previewPending: false,
          previewError: undefined,
          basisToken: result.basisToken,
          estimate: result.estimate,
          pack: result.pack,
          quantityBaseline,
          ...(current.quantityEntered || current.breakdown ? {} : quantityBaseline),
          needsReview: current.needsReview || !!current.breakdown && (
            current.unitId !== result.unitId || Number(current.quantity) !== Number(result.quantity)
          ),
        };
        next.quantityEntered = current.quantityEntered && differsFromBaseline(next);
        return { ...prev, [lineId]: next };
      });
    },
    onError: (error, { lineId, productId, size, revision }) => {
      if (revision !== previewRevision.current) return;
      setDrafts((prev) => {
        const current = prev[lineId];
        if (!current || current.productId !== productId || current.format?.unitsPerCase !== size) return prev;
        return { ...prev, [lineId]: { ...current, previewPending: false, previewError: error } };
      });
    },
  });
  const requestPreview = preview.mutate;
  useEffect(() => {
    const previous = previousReview.current;
    previousReview.current = data;
    if (previous.reviewToken === data.reviewToken) return;
    previewRevision.current++;
    const updated: Record<string, Draft> = {};
    for (const row of data.lines) {
      const lineId = row.line.lineId;
      const old = previous.lines.find((r) => r.line.lineId === lineId);
      const saved = drafts[lineId];
      if (!old || !saved) continue;
      const rebased = rebaseDraft(old, row, saved,
        previous.effectiveStoreId !== data.effectiveStoreId ||
        !data.effectiveStoreId && previous.merchantTextRaw !== data.merchantTextRaw, data.products);
      updated[lineId] = rebased;
      if (rebased.previewPending && rebased.productId) {
        requestPreview({ lineId, productId: rebased.productId, size: rebased.format?.unitsPerCase,
          revision: previewRevision.current });
      }
    }
    setDrafts(updated);
  }, [data, drafts, requestPreview]);
  const change = (row: ReviewRow, next: Draft) => {
    const lineId = row.line.lineId;
    const previous = draft(row);
    const changedMatch =
      previous.productId !== next.productId || previous.stagedProductId !== next.stagedProductId;
    const changedItem = changedMatch || previous.skuId !== next.skuId ||
      previous.unitId !== next.unitId && previous.breakdown === next.breakdown;
    if (changedItem)
      next = { ...next, format: row.approvedPerCase == null || next.breakdown ? undefined : { unitsPerCase: null } };
    if (changedMatch) next = {
      ...next, approveStoreItem: undefined, previewPending: false, previewError: undefined,
      pack: null,
      format: row.itemSource || next.breakdown ? undefined : next.format,
    };
    if (previous.pack && previous.unitId !== next.unitId && !changedMatch && !next.breakdown)
      next = { ...next, quantity: '', quantityEntered: false };
    if (row.itemSource && row.observedCases != null && !row.measured &&
        (changedMatch || previous.format !== next.format && previous.unitId === next.unitId)) {
      next = { ...next, quantity: next.breakdown ? next.quantity : '', quantityEntered: false };
      if (next.productId) {
        requestPreview({ lineId, productId: next.productId, size: next.format?.unitsPerCase,
          revision: previewRevision.current });
        next = { ...next, previewPending: true, previewError: undefined };
      }
    }
    if (!changedItem && row.observedCases != null && previous.format !== next.format &&
        next.format && !row.measured) {
      next = {
        ...next,
        ...(next.breakdown && {
          breakdown: { ...next.breakdown, quantityPerPack: next.format.unitsPerCase },
          edited: { ...next.edited, breakdown: true },
        }),
        quantity: next.format.unitsPerCase == null ? '' : Number(row.observedCases) * next.format.unitsPerCase,
      };
    }
    if (row.measured && changedMatch) {
      const deliberate = Number(previous.quantity) > 0 &&
        (previous.quantityEntered || previous.quantityBaseline?.deliberate || !!previous.breakdown);
      next = {
        ...next,
        estimate: null,
        basisToken: null,
        quantityBaseline: undefined,
        quantityEntered: deliberate ?? false,
        ...(deliberate ? {} : { quantity: '', unitId: next.newProductDefaultUnitId ?? '' }),
      };
      if (next.productId) {
        requestPreview({ lineId, productId: next.productId, size: next.format?.unitsPerCase,
          revision: previewRevision.current });
        next = { ...next, previewPending: true, previewError: undefined };
      }
    }
    setDrafts((prev) => ({ ...prev, [lineId]: next }));
  };
  const skip = () => setDeck(applySkip(order, stack));
  const back = () => setDeck(applyBack(order, stack));
  const jump = (row: ReviewRow) => {
    const lineId = row.line.lineId;
    switch (sectionFor(row)) {
      case 'needs':
        setDeck({ order: [lineId, ...order.filter((item) => item !== lineId)], skipStack: stack });
        card.current?.scrollIntoView({ block: 'center' });
        break;
      case 'confirmed':
        if (row.line.status === 'Confirmed') {
          setDrawer(lineId);
          return;
        }
    }
    const item = document.getElementById('item-' + lineId);
    item?.scrollIntoView({ block: 'center' });
    item?.animate?.(
      [{ background: 'var(--color-warning-bg)' }, { background: 'transparent' }],
      900,
    );
  };

  useEffect(() => {
    const keydown = (event: KeyboardEvent) => {
      if (
        busy ||
        header ||
        drawer ||
        event.ctrlKey ||
        event.metaKey ||
        event.altKey ||
        event.repeat ||
        (event.target instanceof HTMLElement &&
          event.target.closest('input,select,textarea,button,a,[contenteditable]'))
      )
        return;
      const key = event.key.toLowerCase();
      if (key === 'u' && undo) transition(undo.lineId, undo.action);
      else if (key === 'z') back();
      else if (!active) return;
      else if (key === 'enter' || key === 'arrowright') form.current?.requestSubmit();
      else if (key === 'x' || key === 'arrowleft') transition(active.line.lineId, 'dismiss');
      else if (key === 's') skip();
      else if (key === 'm') change(active, selectProduct(draft(active)));
      else if (key === 'n')
        change(active, selectNewProduct(draft(active), active,
          active.line.newProductName || active.prefill.productName || active.line.receiptText));
      else if (/^[1-9]$/.test(key)) {
        const alt = active.alternatives?.[Number(key) - 1];
        if (alt)
          change(
            active,
            selectProduct(
              draft(active),
              data.products.find((p) => p.id === alt.productId),
            ),
          );
      } else return;
      event.preventDefault();
    };
    window.addEventListener('keydown', keydown);
    return () => window.removeEventListener('keydown', keydown);
  });

  function editor(row: ReviewRow, editing: boolean) {
    const current = draft(row);
    const loadingCount = current.previewPending;
    const clearing = !!current.pack && (current.format?.unitsPerCase === null ||
      current.pack.cleared && !current.format);
    const canSave = !current.previewError &&
      (complete(current, row) || clearing && !!current.productId && !current.needsReview && !current.breakdown?.portions);
    return (
      <form
        ref={editing ? undefined : form}
        className={styles.stack}
        onSubmit={(e) => {
          e.preventDefault();
          if (!loadingCount && canSave) send({ kind: 'save', lineId: row.line.lineId, draft: current });
        }}
      >
        <LineFields
          row={row}
          options={data}
          staged={data.stagedProducts ?? []}
          draft={current}
          onChange={(next) => change(row, next)}
        />
        <Alert error={current.previewError ?? null} />
        <div className={styles.actions}>
          <button className={primary} disabled={!canSave || busy || loadingCount}>
            {clearing ? 'Save draft' : editing ? 'Save changes' : 'Confirm'}
          </button>
          <button
            type="button"
            className={secondary}
            onClick={() => transition(row.line.lineId, 'dismiss')}
          >
            {editing ? 'Not pantry stock — remove' : 'Not pantry stock'}
          </button>
          {editing ? (
            <button
              type="button"
              className={ghost}
              onClick={() => current.breakdown
                ? change(row, selectProduct(current))
                : transition(row.line.lineId, 'reopen')}
            >
              Wrong product — review again
            </button>
          ) : (
            <>
              <button className={ghost} type="button" disabled={order.length < 2} onClick={skip}>
                Skip
              </button>
              {stack.length > 0 && (
                <button type="button" className={ghost} onClick={back}>
                  Undo skip
                </button>
              )}
            </>
          )}
        </div>
      </form>
    );
  }
  const opacity = stampOpacity(dx);
  return (
    <div className={ui.page}>
      <PageHeader
        title="Review receipt"
        backTo="/intake/history"
        backLabel="Intake history"
        subtitle={
          (data.scanVia === 'manual' ? 'Entered manually' : 'Receipt photo') +
          ' · ' +
          data.scannedLabel
        }
      />
      <fieldset disabled={busy} className={styles.stack}>
        <div className={styles.review}>
          <aside className={styles.receipt}>
            <div className={styles.row}>
              <strong>{data.merchantText}</strong>
              <button
                className={ghost}
                type="button"
                onClick={() => {
                  mutation.reset();
                  setHeader(true);
                }}
              >
                Edit receipt
              </button>
            </div>
            <div>
              {[data.storeBranch, data.purchaseDate ?? data.sessionDate, data.purchaseTime]
                .filter(Boolean)
                .join(' · ')}
            </div>
            <div className={styles.rail}>
              {data.lines.map((row) => {
                const pool = sectionFor(row);
                return (
                  <button
                    key={row.line.lineId}
                    className={styles.railLine}
                    aria-current={row === active}
                    onClick={() => jump(row)}
                  >
                    <span>
                      {pool === 'confirmed'
                        ? '✓'
                        : pool === 'skipped'
                          ? '×'
                          : pool === 'sure'
                            ? '○'
                            : '●'}
                    </span>
                    <span className={pool === 'skipped' ? styles.dismissed : undefined}>
                      {row.line.receiptText}
                    </span>
                    <span>{fmt(priceFor(row, pool === 'needs' ? drafts[row.line.lineId] : undefined))}</span>
                  </button>
                );
              })}
            </div>
            {data.subtotal != null && (
              <div className={styles.row}>
                Subtotal <span>{fmt(data.subtotal)}</span>
              </div>
            )}
            {data.tax != null && (
              <div className={styles.row}>
                Tax <span>{fmt(data.tax)}</span>
              </div>
            )}
            <div className={styles.row}>
              <strong>Total</strong>
              <strong>{fmt(data.total)}</strong>
            </div>
            {data.payment && <div>{data.payment}</div>}
            {data.receiptNo && <div>Receipt #{data.receiptNo}</div>}
            <p className={ui.hint}>
              {fmt(value)} going to pantry · {fmt(undecided)} undecided · {fmt(fees)} skipped
              {data.tax != null && ' · ' + fmt(data.tax) + ' tax'}
              {reconciled && ' ✓'}
            </p>
          </aside>
          <div className={styles.stack}>
            <div ref={card}>
              {active && (
                <div
                  key={active.line.lineId}
                  className={styles.card}
                  style={{ transform: cardTransform(dx) }}
                >
                  <Card
                    title="Judgement calls"
                    badge={<Badge tone="warning">{needs.length} left</Badge>}
                  >
                    <div
                      className={styles.drag}
                      onPointerDown={(event) => {
                        if (!event.isPrimary || event.button !== 0) return;
                        event.currentTarget.setPointerCapture(event.pointerId);
                        drag.current = event.clientX;
                      }}
                      onPointerMove={(event) => {
                        if (drag.current != null) setDx(event.clientX - drag.current);
                      }}
                      onPointerCancel={() => {
                        drag.current = null;
                        setDx(0);
                      }}
                      onPointerUp={(event) => {
                        if (drag.current === null) return;
                        const decision = swipeVerb(event.clientX - drag.current);
                        drag.current = null;
                        setDx(0);
                        if (decision === 'confirm') form.current?.requestSubmit();
                        if (decision === 'reject') transition(active.line.lineId, 'dismiss');
                      }}
                    >
                      <span style={{ opacity: opacity.reject }}>Not stock</span>
                      <strong>{active.line.receiptText}</strong>
                      <span style={{ opacity: opacity.confirm }}>Confirm</span>
                    </div>
                    <p className={ui.hint}>
                      {demoted.includes(active.line.lineId)
                        ? 'Double-check this match.'
                        : active.prefill.productId
                          ? 'Check the match and details.'
                          : 'Choose a product or create one.'}
                    </p>
                    {editor(active, false)}
                  </Card>
                </div>
              )}
            </div>
            {sure.length > 0 && (
              <Card title="Confirm the sure things">
                {sure.map((row) => (
                  <label
                    className={styles.row}
                    key={row.line.lineId}
                    id={'item-' + row.line.lineId}
                  >
                    <input
                      type="checkbox"
                      checked
                      onChange={() => setDemoted((prev) => [...prev, row.line.lineId])}
                    />
                    <LineSummary row={row} data={data} />
                  </label>
                ))}
                <button
                  className={secondary}
                  onClick={() => send({ kind: 'bulk', ids: sure.map((r) => r.line.lineId) })}
                >
                  Confirm {sure.length} {sure.length === 1 ? 'match' : 'matches'}
                </button>
              </Card>
            )}
            {confirmed.length > 0 && (
              <Card title="Confirmed" badge={<Badge tone="success">{confirmed.length}</Badge>}>
                {confirmed.map((row) => (
                  <button
                    key={row.line.lineId}
                    id={'item-' + row.line.lineId}
                    className={styles.line}
                    disabled={row.line.status === 'Committed'}
                    onClick={() => {
                      mutation.reset();
                      setDrawer(row.line.lineId);
                    }}
                  >
                    <LineSummary row={row} data={data} />
                    <span>{row.line.status === 'Committed' ? 'Added' : 'Edit'}</span>
                  </button>
                ))}
              </Card>
            )}
            {skipped.length > 0 && (
              <Card title="Skipped">
                {skipped.map((row) => (
                  <div key={row.line.lineId} id={'item-' + row.line.lineId} className={styles.row}>
                    <span>{row.line.receiptText}</span>
                    <button
                      className={ghost}
                      onClick={() => transition(row.line.lineId, 'restore')}
                    >
                      Add anyway
                    </button>
                  </div>
                ))}
              </Card>
            )}
          </div>
        </div>
        <div className={styles.bar}>
          <Alert error={mutation.error} />
          <button
            className={ghost}
            onClick={() => {
              if (window.confirm('Discard this receipt and its review?')) send({ kind: 'discard' });
            }}
          >
            Discard
          </button>
          {undo && (
            <button className={ghost} onClick={() => transition(undo.lineId, undo.action)}>
              Undo
            </button>
          )}
          <div className={ui.rowMain}>
            <strong>
              {confirmed.length} confirmed · {fmt(value)}
            </strong>
            {pending > 0 && <span>{pending} left to review</span>}
            {data.trailingAverageBasket != null && (
              <span className={ui.hint}>
                Basket {fmt(data.total ?? value)} vs avg {fmt(data.trailingAverageBasket)}
              </span>
            )}
          </div>
          <button
            className={primary}
            disabled={pending > 0 || busy}
            onClick={() => send({ kind: 'commit' })}
          >
            {confirmed.some((row) => row.line.status === 'Confirmed')
              ? 'Add to pantry'
              : 'Finish receipt'}
          </button>
        </div>
      </fieldset>
      {header && (
        <HeaderEditor
          data={data}
          busy={busy}
          onSubmit={send}
          onClose={() => setHeader(false)}
          error={mutation.error}
        />
      )}
      {editing && (
        <Sheet open title={editing.line.receiptText} onClose={() => setDrawer(undefined)}>
          <Alert error={mutation.error} />
          <fieldset className={styles.stack} disabled={busy}>
            {editor(editing, true)}
          </fieldset>
        </Sheet>
      )}
    </div>
  );
}
