import { useEffect, useState, type FormEvent } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import {
  pantryApi,
  type PantryAddStockOptionsResponse,
  type PantryProductDetailResponse,
} from '../../api/slice3';
import { ApiError } from '../../api/client';
import { Sheet, uiStyles } from '../../components/ui/Primitives';
import styles from './PantryPage.module.css';

const DIMENSIONS = ['Mass', 'Volume', 'Count'] as const;

function UnitSelectOptions({ units }: { units: PantryAddStockOptionsResponse['units'] }) {
  return (
    <>
      {DIMENSIONS.map((dim) => {
        const group = units.filter((u) => u.dimension === dim);
        if (group.length === 0) return null;
        return (
          <optgroup key={dim} label={dim}>
            {group.map((u) => (
              <option key={u.id} value={u.id}>
                {u.code} — {u.name}
              </option>
            ))}
          </optgroup>
        );
      })}
    </>
  );
}

function fmt(n: number): string {
  return parseFloat(n.toFixed(3)).toString();
}

export function ConsumeSheet({
  open,
  product,
  targetEntryId,
  options,
  onClose,
  onSuccess,
}: {
  open: boolean;
  product: PantryProductDetailResponse;
  targetEntryId: string | null;
  options?: PantryAddStockOptionsResponse;
  onClose: () => void;
  onSuccess: (updated: PantryProductDetailResponse, notice: string | null) => void;
}) {
  const [amount, setAmount] = useState('');
  const [unitId, setUnitId] = useState(product.defaultUnitId);
  const [reason, setReason] = useState<'Consumed' | 'Discarded' | 'Correction'>('Consumed');
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (open) {
      setAmount('');
      setUnitId(product.defaultUnitId);
      setReason('Consumed');
      setError(null);
    }
  }, [open, product.defaultUnitId, targetEntryId]);

  const mutation = useMutation({
    mutationFn: () =>
      pantryApi.consume(product.productId, {
        amount: Number(amount),
        unitId,
        reason,
        targetEntryId,
      }),
    onSuccess: (res) => {
      onSuccess(res.detail, res.notice ?? null);
      onClose();
    },
    onError: (err) => setError(err instanceof ApiError ? err.message : 'Could not consume stock.'),
  });

  return (
    <Sheet open={open} title="Use or discard stock" onClose={onClose}>
      <form
        onSubmit={(e: FormEvent) => {
          e.preventDefault();
          setError(null);
          mutation.mutate();
        }}
        className={uiStyles.cardBody}
        style={{ padding: 0 }}
      >
        {error && (
          <div className={uiStyles.errorBanner} role="alert">
            {error}
          </div>
        )}
        {targetEntryId && (
          <p className={uiStyles.hint}>Deducting from the selected lot only.</p>
        )}

        <div className={uiStyles.field}>
          <label className={uiStyles.label} htmlFor="consume-amount">
            Amount
          </label>
          <input
            id="consume-amount"
            type="number"
            step="any"
            min="0.000001"
            required
            className={uiStyles.input}
            value={amount}
            onChange={(e) => setAmount(e.target.value)}
          />
        </div>

        <div className={uiStyles.field}>
          <label className={uiStyles.label} htmlFor="consume-unit">
            Unit
          </label>
          <select
            id="consume-unit"
            className={uiStyles.select}
            required
            value={unitId}
            onChange={(e) => setUnitId(e.target.value)}
          >
            <option value="">Choose a unit…</option>
            {options && <UnitSelectOptions units={options.units} />}
          </select>
        </div>

        <div className={uiStyles.field}>
          <label className={uiStyles.label} htmlFor="consume-reason">
            Reason
          </label>
          <select
            id="consume-reason"
            className={uiStyles.select}
            value={reason}
            onChange={(e) => setReason(e.target.value as 'Consumed' | 'Discarded' | 'Correction')}
          >
            <option value="Consumed">Used</option>
            <option value="Discarded">Discarded / wasted</option>
            <option value="Correction">Correction</option>
          </select>
        </div>

        <button
          type="submit"
          className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
          disabled={mutation.isPending}
        >
          {mutation.isPending ? 'Saving…' : 'Confirm'}
        </button>
      </form>
    </Sheet>
  );
}

export function ProductAddStockSheet({
  open,
  product,
  options,
  onClose,
  onSuccess,
}: {
  open: boolean;
  product: PantryProductDetailResponse;
  options?: PantryAddStockOptionsResponse;
  onClose: () => void;
  onSuccess: (updated: PantryProductDetailResponse) => void;
}) {
  const [quantity, setQuantity] = useState('');
  const [unitId, setUnitId] = useState(product.defaultUnitId);
  const [locationId, setLocationId] = useState('');
  const [expiryDate, setExpiryDate] = useState('');
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (open) {
      setQuantity('');
      setUnitId(product.defaultUnitId);
      setLocationId('');
      setExpiryDate('');
      setError(null);
    }
  }, [open, product.defaultUnitId]);

  const mutation = useMutation({
    mutationFn: () =>
      pantryApi.addProductStock(product.productId, {
        quantity: Number(quantity),
        unitId,
        locationId,
        expiryDate: expiryDate.trim() || null,
      }),
    onSuccess: (updated) => {
      onSuccess(updated);
      onClose();
    },
    onError: (err) => setError(err instanceof ApiError ? err.message : 'Could not add stock.'),
  });

  return (
    <Sheet open={open} title={`Add stock — ${product.name}`} onClose={onClose}>
      <form
        onSubmit={(e: FormEvent) => {
          e.preventDefault();
          setError(null);
          mutation.mutate();
        }}
        className={uiStyles.cardBody}
        style={{ padding: 0 }}
      >
        {error && (
          <div className={uiStyles.errorBanner} role="alert">
            {error}
          </div>
        )}
        <div className={uiStyles.field}>
          <label className={uiStyles.label} htmlFor="pd-add-qty">
            Quantity
          </label>
          <input
            id="pd-add-qty"
            type="number"
            step="any"
            min="0.000001"
            required
            className={uiStyles.input}
            value={quantity}
            onChange={(e) => setQuantity(e.target.value)}
          />
        </div>
        <div className={uiStyles.field}>
          <label className={uiStyles.label} htmlFor="pd-add-unit">
            Unit
          </label>
          <select
            id="pd-add-unit"
            className={uiStyles.select}
            required
            value={unitId}
            onChange={(e) => setUnitId(e.target.value)}
          >
            <option value="">Choose a unit…</option>
            {options && <UnitSelectOptions units={options.units} />}
          </select>
        </div>
        <div className={uiStyles.field}>
          <label className={uiStyles.label} htmlFor="pd-add-loc">
            Location
          </label>
          <select
            id="pd-add-loc"
            className={uiStyles.select}
            required
            value={locationId}
            onChange={(e) => setLocationId(e.target.value)}
          >
            <option value="">Choose a location…</option>
            {(options?.locations ?? []).map((l) => (
              <option key={l.id} value={l.id}>
                {l.name}
                {l.isFrozen ? ' ❄' : ''}
              </option>
            ))}
          </select>
        </div>
        <div className={uiStyles.field}>
          <label className={uiStyles.label} htmlFor="pd-add-exp">
            Expiry date (optional)
          </label>
          <input
            id="pd-add-exp"
            type="date"
            className={uiStyles.input}
            value={expiryDate}
            onChange={(e) => setExpiryDate(e.target.value)}
          />
          <span className={uiStyles.hint}>Leave blank to use the product&apos;s default.</span>
        </div>
        <button
          type="submit"
          className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
          disabled={mutation.isPending}
        >
          {mutation.isPending ? 'Adding…' : 'Add stock'}
        </button>
      </form>
    </Sheet>
  );
}

export function MoveLotSheet({
  productId,
  entryId,
  onClose,
  onSuccess,
}: {
  productId: string;
  entryId: string | null;
  onClose: () => void;
  onSuccess: (updated: PantryProductDetailResponse) => void;
}) {
  const previewQuery = useQuery({
    queryKey: ['pantry', 'move-preview', productId, entryId],
    queryFn: () => pantryApi.getMovePreview(productId, entryId!),
    enabled: Boolean(entryId),
  });

  const preview = previewQuery.data;
  const [locationId, setLocationId] = useState('');
  const [quantity, setQuantity] = useState('');
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!preview) return;
    setLocationId(preview.defaultDestinationId);
    setQuantity(String(preview.lotQuantity));
    setError(null);
  }, [preview]);

  const mutation = useMutation({
    mutationFn: () =>
      pantryApi.moveLot(productId, entryId!, { locationId, quantity: Number(quantity) }),
    onSuccess: (updated) => {
      onSuccess(updated);
      onClose();
    },
    onError: (err) => setError(err instanceof ApiError ? err.message : 'Could not move lot.'),
  });

  const selectedDest = preview?.destinations.find((d) => d.id === locationId);
  const lotQty = Number(preview?.lotQuantity ?? 0);
  const enteredQty = Number(quantity || 0);
  const isPartial = enteredQty > 0 && enteredQty < lotQty;

  const moveKind: 'freeze' | 'thaw' | 'move' =
    preview && selectedDest
      ? !preview.sourceIsFrozen && selectedDest.isFrozen
        ? 'freeze'
        : preview.sourceIsFrozen && !selectedDest.isFrozen
          ? 'thaw'
          : 'move'
      : 'move';

  const activePreview =
    moveKind === 'freeze'
      ? preview?.freezePreview
      : moveKind === 'thaw'
        ? preview?.thawPreview
        : null;

  const ctaVerb = moveKind === 'freeze' ? 'Freeze' : moveKind === 'thaw' ? 'Thaw' : 'Move';
  const ctaLabel =
    preview && selectedDest
      ? `${ctaVerb} ${fmt(enteredQty || lotQty)} ${preview.unitCode} → ${selectedDest.name}`
      : 'Move';

  return (
    <Sheet open={Boolean(entryId)} title="Move stock" onClose={onClose}>
      {previewQuery.isLoading && <p className={uiStyles.hint}>Loading move options…</p>}
      {preview && (
        <form
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            setError(null);
            mutation.mutate();
          }}
          className={uiStyles.cardBody}
          style={{ padding: 0 }}
        >
          {error && (
            <div className={uiStyles.errorBanner} role="alert">
              {error}
            </div>
          )}

          <div className={styles.previewBox}>
            <strong>
              {fmt(lotQty)} {preview.unitCode} · {preview.sourceLocationName}
            </strong>
            <span className={uiStyles.hint}>
              Current expiry: {preview.existingExpiryDisplay}
              {preview.transitionFactDisplay ? ` · ${preview.transitionFactDisplay}` : ''}
            </span>
          </div>

          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="move-dest">
              Destination
            </label>
            <select
              id="move-dest"
              className={uiStyles.select}
              required
              value={locationId}
              onChange={(e) => setLocationId(e.target.value)}
            >
              {preview.destinations.map((d) => (
                <option key={d.id} value={d.id} disabled={d.isCurrent}>
                  {d.name}
                  {d.isFrozen ? ' ❄' : ''}
                  {d.isCurrent ? ' (current)' : ''}
                </option>
              ))}
            </select>
          </div>

          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="move-qty">
              Quantity ({preview.unitCode})
            </label>
            <div className={uiStyles.inlineForm}>
              <input
                id="move-qty"
                type="number"
                step="any"
                min="0.000001"
                max={lotQty}
                required
                className={uiStyles.input}
                style={{ flex: 1 }}
                value={quantity}
                onChange={(e) => setQuantity(e.target.value)}
              />
              {isPartial && (
                <button
                  type="button"
                  className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                  onClick={() => setQuantity(String(lotQty))}
                >
                  Move all
                </button>
              )}
            </div>
            {isPartial && (
              <span className={uiStyles.hint}>
                Splits lot: {fmt(lotQty - enteredQty)} {preview.unitCode} stays in{' '}
                {preview.sourceLocationName}.
              </span>
            )}
          </div>

          {moveKind === 'freeze' && preview.thawedAtDisplay && (
            <div className={styles.warningBanner} role="alert">
              Previously thawed on {preview.thawedAtDisplay} — refreezing may affect quality.
            </div>
          )}

          {selectedDest && (
            <div className={styles.previewBox}>
              <span className={uiStyles.eyebrow}>Effect preview</span>
              <div>
                <strong>Location:</strong> {preview.sourceLocationName} → {selectedDest.name}
              </div>
              <div>
                <strong>Expiry:</strong>{' '}
                {activePreview
                  ? activePreview.kind === 'Never'
                    ? 'Never expires'
                    : activePreview.kind === 'Days'
                      ? activePreview.candidateDisplay
                      : preview.existingExpiryDisplay
                  : preview.existingExpiryDisplay}
              </div>
              {activePreview && <span className={uiStyles.hint}>{activePreview.note}</span>}
            </div>
          )}

          <button
            type="submit"
            className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
            disabled={!selectedDest || selectedDest.isCurrent || mutation.isPending}
          >
            {mutation.isPending ? 'Moving…' : ctaLabel}
          </button>
        </form>
      )}
    </Sheet>
  );
}

export function ThresholdSheet({
  open,
  product,
  onClose,
  onSuccess,
}: {
  open: boolean;
  product: PantryProductDetailResponse;
  onClose: () => void;
  onSuccess: (updated: PantryProductDetailResponse) => void;
}) {
  const [threshold, setThreshold] = useState('');
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (open) {
      setThreshold(product.lowStockThreshold != null ? String(product.lowStockThreshold) : '');
      setError(null);
    }
  }, [open, product.lowStockThreshold]);

  const mutation = useMutation({
    mutationFn: () =>
      pantryApi.setThreshold(
        product.productId,
        threshold.trim() === '' || Number(threshold) <= 0 ? null : Number(threshold),
      ),
    onSuccess: (updated) => {
      onSuccess(updated);
      onClose();
    },
    onError: (err) => setError(err instanceof ApiError ? err.message : 'Could not save alert.'),
  });

  return (
    <Sheet open={open} title="Low-stock alert" onClose={onClose}>
      <form
        onSubmit={(e: FormEvent) => {
          e.preventDefault();
          setError(null);
          mutation.mutate();
        }}
        className={uiStyles.cardBody}
        style={{ padding: 0 }}
      >
        {error && (
          <div className={uiStyles.errorBanner} role="alert">
            {error}
          </div>
        )}
        <div className={uiStyles.field}>
          <label className={uiStyles.label} htmlFor="threshold-val">
            Alert below ({product.displayUnitCode})
          </label>
          <input
            id="threshold-val"
            type="number"
            step="any"
            min={0}
            className={uiStyles.input}
            placeholder="Leave blank to disable"
            value={threshold}
            onChange={(e) => setThreshold(e.target.value)}
          />
          <span className={uiStyles.hint}>
            {product.isParentProduct
              ? 'Compares against combined on-hand stock across all convertible variants.'
              : 'Highlights this item as running low and suggests restocking in Shopping.'}
          </span>
        </div>
        <button
          type="submit"
          className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
          disabled={mutation.isPending}
        >
          {mutation.isPending ? 'Saving…' : 'Save alert'}
        </button>
      </form>
    </Sheet>
  );
}

export function PriceSheet({
  open,
  product,
  options,
  onClose,
  onSuccess,
}: {
  open: boolean;
  product: PantryProductDetailResponse;
  options?: PantryAddStockOptionsResponse;
  onClose: () => void;
  onSuccess: (updated: PantryProductDetailResponse) => void;
}) {
  const [price, setPrice] = useState('');
  const [quantity, setQuantity] = useState('1');
  const [unitId, setUnitId] = useState(product.defaultUnitId);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (open) {
      setPrice('');
      setQuantity('1');
      setUnitId(product.defaultUnitId);
      setError(null);
    }
  }, [open, product.defaultUnitId]);

  const mutation = useMutation({
    mutationFn: () =>
      pantryApi.setPrice(product.productId, {
        price: Number(price),
        quantity: Number(quantity),
        unitId,
      }),
    onSuccess: (updated) => {
      onSuccess(updated);
      onClose();
    },
    onError: (err) => setError(err instanceof ApiError ? err.message : 'Could not record price.'),
  });

  return (
    <Sheet open={open} title="Set price estimate" onClose={onClose}>
      <form
        onSubmit={(e: FormEvent) => {
          e.preventDefault();
          setError(null);
          mutation.mutate();
        }}
        className={uiStyles.cardBody}
        style={{ padding: 0 }}
      >
        {error && (
          <div className={uiStyles.errorBanner} role="alert">
            {error}
          </div>
        )}
        <div className={uiStyles.field}>
          <label className={uiStyles.label} htmlFor="price-val">
            Price
          </label>
          <input
            id="price-val"
            type="number"
            step="0.01"
            min="0.01"
            required
            className={uiStyles.input}
            value={price}
            onChange={(e) => setPrice(e.target.value)}
          />
        </div>
        <div className={uiStyles.formGrid}>
          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="price-qty">
              For quantity
            </label>
            <input
              id="price-qty"
              type="number"
              step="any"
              min="0.000001"
              required
              className={uiStyles.input}
              value={quantity}
              onChange={(e) => setQuantity(e.target.value)}
            />
          </div>
          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="price-unit">
              Unit
            </label>
            <select
              id="price-unit"
              className={uiStyles.select}
              required
              value={unitId}
              onChange={(e) => setUnitId(e.target.value)}
            >
              {options && <UnitSelectOptions units={options.units} />}
            </select>
          </div>
        </div>
        <span className={uiStyles.hint}>
          Recorded as a manual household estimate used for recipe costing and shopping estimates.
        </span>
        <button
          type="submit"
          className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
          disabled={mutation.isPending}
        >
          {mutation.isPending ? 'Saving…' : 'Save price'}
        </button>
      </form>
    </Sheet>
  );
}

export function AmendPurchaseSheet({
  productId,
  entryId,
  onClose,
  onSuccess,
}: {
  productId: string;
  entryId: string | null;
  onClose: () => void;
  onSuccess: (updated: PantryProductDetailResponse, toast: string) => void;
}) {
  const previewQuery = useQuery({
    queryKey: ['pantry', 'amend-preview', productId, entryId],
    queryFn: () => pantryApi.getAmendPreview(productId, entryId!),
    enabled: Boolean(entryId),
  });

  const preview = previewQuery.data;
  const [quantity, setQuantity] = useState('');
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!preview) return;
    const current = preview.previouslyFixedQuantity ?? preview.enteredQuantity;
    setQuantity(String(current));
    setError(null);
  }, [preview]);

  const mutation = useMutation({
    mutationFn: () => pantryApi.amendPurchase(productId, entryId!, Number(quantity)),
    onSuccess: (res) => {
      onSuccess(res.detail, res.toast);
      onClose();
    },
    onError: (err) => setError(err instanceof ApiError ? err.message : 'Could not amend purchase.'),
  });

  const currentQty = Number(preview?.previouslyFixedQuantity ?? preview?.enteredQuantity ?? 0);
  const consumed = Number(preview?.consumedTotal ?? 0);
  const nextQty = Number(quantity);
  const delta = Number.isNaN(nextQty) ? 0 : nextQty - currentQty;
  const isUnchanged = Math.abs(delta) < 1e-9;
  const belowConsumed = !Number.isNaN(nextQty) && nextQty < consumed;
  const invalidQty = Number.isNaN(nextQty) || nextQty <= 0 || belowConsumed;

  const beforeOnHand = Math.max(0, currentQty - consumed);
  const afterOnHand = Math.max(0, nextQty - consumed);
  const priceNum = preview?.price != null ? Number(preview.price) : null;

  return (
    <Sheet open={Boolean(entryId)} title="Fix purchase entry" onClose={onClose}>
      {previewQuery.isLoading && <p className={uiStyles.hint}>Loading purchase entry…</p>}
      {preview && preview.blocked && (
        <div className={uiStyles.cardBody} style={{ padding: 0 }}>
          <div className={styles.warningBanner} role="alert">
            {preview.blockedMessage}
          </div>
          <p className={uiStyles.hint}>
            If your shelf quantity is off, adjust it with Take Stock or Consume instead.
          </p>
          <button
            type="button"
            className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
            onClick={onClose}
          >
            Close
          </button>
        </div>
      )}

      {preview && !preview.blocked && (
        <form
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            setError(null);
            mutation.mutate();
          }}
          className={uiStyles.cardBody}
          style={{ padding: 0 }}
        >
          {error && (
            <div className={uiStyles.errorBanner} role="alert">
              {error}
            </div>
          )}

          <div className={styles.previewBox}>
            <span className={uiStyles.eyebrow}>
              {preview.merchantText ?? 'Unknown store'} · receipt scanned {preview.receiptDateDisplay}
            </span>
            <strong>{preview.receiptLineText}</strong>
            <span className={uiStyles.hint}>
              Quantity entered at review: {fmt(Number(preview.enteredQuantity))} {preview.unitCode}
              {preview.previouslyFixedQuantity != null
                ? ` · previously fixed to ${fmt(Number(preview.previouslyFixedQuantity))} ${preview.unitCode}`
                : ''}
            </span>
          </div>

          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="amend-qty">
              Corrected quantity ({preview.unitCode})
            </label>
            <input
              id="amend-qty"
              type="number"
              step="any"
              min={consumed > 0 ? consumed : 0.000001}
              required
              className={uiStyles.input}
              value={quantity}
              onChange={(e) => setQuantity(e.target.value)}
            />
            {belowConsumed && (
              <span className={uiStyles.fieldError}>
                Cannot be less than {fmt(consumed)} {preview.unitCode} already consumed from this lot.
              </span>
            )}
          </div>

          <div className={styles.previewBox}>
            <span className={uiStyles.eyebrow}>Effect of this fix</span>
            <div>
              <strong>On hand (this lot):</strong> {fmt(beforeOnHand)} →{' '}
              {!invalidQty ? fmt(afterOnHand) : '—'} {preview.unitCode}{' '}
              {!invalidQty && !isUnchanged && (
                <span className={delta > 0 ? styles.deltaPos : styles.deltaNeg}>
                  ({delta > 0 ? '+' : ''}
                  {fmt(delta)})
                </span>
              )}
            </div>
            <div>
              <strong>Unit price:</strong>{' '}
              {priceNum != null && !invalidQty && currentQty > 0
                ? `${preview.currencySymbol}${(priceNum / currentQty).toFixed(2)} → ${preview.currencySymbol}${(priceNum / nextQty).toFixed(2)} / ${preview.unitCode}`
                : 'Not tracked for this line'}
            </div>
          </div>

          <button
            type="submit"
            className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
            disabled={invalidQty || isUnchanged || mutation.isPending}
          >
            {mutation.isPending ? 'Saving…' : 'Save fix'}
          </button>
        </form>
      )}
    </Sheet>
  );
}
