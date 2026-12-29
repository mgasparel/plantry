import { useId, useState } from 'react';
import type { IntakeOptions, PurchasePortion, ReviewRow, StagedProduct } from '../../api/slice6';
import { Badge, SegmentedControl, uiStyles as ui } from '../../components/ui/Primitives';
import { approvedSizeFor, caseSizeFor, differsFromBaseline, selectManualProduct, selectNewProduct, selectProduct, selectStaged, type Draft } from './intakeReviewLogic';
import { ghost, secondary } from './IntakeCommon';
import styles from './Intake.module.css';

export type StoreSelection = { merchantText: string; selectedStoreId: string | null };

export function StoreField({
  stores,
  value,
  onChange,
}: {
  stores: IntakeOptions['stores'];
  value: StoreSelection;
  onChange: (s: StoreSelection) => void;
}) {
  const list = useId();
  return (
    <label className={ui.field}>
      Store
      <input
        className={ui.input}
        list={list}
        value={value.merchantText}
        placeholder="Choose or enter a store"
        onChange={(event) => {
          const merchantText = event.target.value;
          onChange({
            merchantText,
            selectedStoreId: stores.find((store) => store.name === merchantText)?.id ?? null,
          });
        }}
      />
      <datalist id={list}>
        {stores.map((store) => (
          <option key={store.id} value={store.name} />
        ))}
      </datalist>
      {value.merchantText.trim() && !value.selectedStoreId && (
        <span className={ui.hint}>New store</span>
      )}
    </label>
  );
}

type Choice = { id: string; name: string; code?: string };
function Picker({
  title,
  choices,
  value,
  onChange,
  optional = false,
  disabled,
}: {
  title: string;
  choices: Choice[];
  value: string | null;
  onChange: (value: string) => void;
  optional?: boolean;
  disabled?: boolean;
}) {
  return (
    <label className={ui.field}>
      <span>{title}</span>
      <select
        className={ui.select}
        required={!optional}
        disabled={disabled}
        value={value ?? ''}
        onChange={(event) => onChange(event.target.value)}
      >
        <option value="">{optional ? 'None' : 'Choose…'}</option>
        {choices.map((option) => (
          <option value={option.id} key={option.id}>
            {option.code ? option.code + ' — ' : ''}
            {option.name}
          </option>
        ))}
      </select>
    </label>
  );
}

export function LineFields({
  options,
  staged = [],
  row,
  draft,
  onChange,
}: {
  options: IntakeOptions;
  staged?: StagedProduct[];
  row?: ReviewRow;
  draft: Draft;
  onChange: (value: Draft) => void;
}) {
  const quantityId = useId();
  const [search, setSearch] = useState('');
  const product = options.products.find((p) => p.id === draft.productId);
  const pack = draft.pack;
  const approvedSize = approvedSizeFor(row, draft);
  const size = caseSizeFor(row, draft);
  const fixedTotal = !!pack || draft.breakdown?.saleUnits != null ||
    !!(row?.observedCases && !row.measured && (size || row.itemSource));
  const update = (change: Partial<Draft>) => {
    if (fixedTotal && change.quantity !== undefined && !('breakdown' in change)) return;
    const next = { ...draft, ...change };
    if (row) {
      next.edited = { ...draft.edited };
      for (const field of ['breakdown', 'locationId', 'expiryDate', 'price', 'unitId', 'skuId', 'newProductName',
        'newProductCategoryId', 'newProductDefaultLocationId', 'newProductDefaultUnitId'] as const) {
        if (field in change) next.edited[field] = true;
      }
    }
    if (row && (change.quantity !== undefined || draft.quantityEntered))
      next.quantityEntered = differsFromBaseline(next);
    onChange(next);
  };
  const choice = row?.itemSource === 'Identifier' || row?.itemSource === 'Description' ||
    row?.itemSource === 'Flagged' || row?.itemSource === 'Ambiguous';
  const match = product && row?.prefill.productId === product.id;
  const stockUnit = options.units.find((u) => u.id === draft.unitId)?.code;
  const clearing = !!pack && (draft.format?.unitsPerCase === null || pack.cleared && !draft.format);
  // Older estimates lack a unit id. Use the original match, never the editable unit.
  const estimateUnitId = draft.estimate?.unitId ??
    options.products.find((p) => p.id === row?.prefill.productId)?.defaults.unitId;
  const estimateUnit = options.units.find((u) => u.id === estimateUnitId)?.code;
  const newProduct = () =>
    onChange(selectNewProduct(draft, row,
      search.trim() || row?.line.newProductName || row?.prefill.productName || row?.line.receiptText || ''));
  const matches = (p: { name: string }) =>
    p.name.toLowerCase().includes(search.trim().toLowerCase());
  const products = options.products.filter(matches).slice(0, 12);
  const stagedMatches = staged.filter(matches);
  return (
    <div className={styles.stack}>
      <SegmentedControl
        ariaLabel="Match"
        value={draft.createNew && !draft.stagedProductId ? 'create' : 'existing'}
        options={[
          { value: 'existing', label: 'Find product' },
          { value: 'create', label: 'New product' },
        ]}
        onChange={(mode) => (mode === 'create' ? newProduct() : onChange(selectProduct(draft)))}
      />
      {draft.stagedProductId ? (
        <div className={styles.actions}>
          <strong>{draft.newProductName}</strong>
          <Badge>New in this review</Badge>
          <button type="button" className={ghost} onClick={() => onChange(selectProduct(draft))}>
            Change match
          </button>
        </div>
      ) : draft.createNew ? (
        <>
          <label className={ui.field}>
            Product name
            <input
              className={ui.input}
              required
              value={draft.newProductName ?? ''}
              onChange={(e) => update({ newProductName: e.target.value })}
            />
          </label>
          <div className={styles.grid}>
            <Picker
              title="Default unit"
              value={draft.newProductDefaultUnitId}
              choices={options.units}
              onChange={(id) =>
                update({ newProductDefaultUnitId: id || null, unitId: draft.unitId || id })
              }
            />
            <Picker
              title="Category"
              optional
              value={draft.newProductCategoryId}
              choices={options.categories}
              onChange={(id) => update({ newProductCategoryId: id || null })}
            />
            <Picker
              title="Default location"
              optional
              value={draft.newProductDefaultLocationId}
              choices={options.locations}
              onChange={(id) =>
                update({
                  newProductDefaultLocationId: id || null,
                  locationId: draft.locationId || id,
                })
              }
            />
          </div>
        </>
      ) : product ? (
        <>
          <div className={styles.actions}>
            <strong>{product.name}</strong>
            <button type="button" className={ghost} onClick={() => onChange(selectProduct(draft))}>
              Change match
            </button>
          </div>
          {row && product.skus.length > 0 && (
            <Picker
              title="Pack size"
              optional
              value={draft.skuId}
              choices={product.skus.map((sku) => ({ id: sku.id, name: sku.label }))}
              onChange={(id) => update({ skuId: id || null })}
            />
          )}
        </>
      ) : (
        <div className={styles.stack}>
          <label className={ui.field}>
            Search products
            <input
              type="search"
              className={ui.input}
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
          </label>
          <div className={styles.hits}>
            {stagedMatches.map((p) => (
              <button
                className={secondary}
                key={p.id}
                type="button"
                onClick={() => onChange(selectStaged(draft, p))}
              >
                {p.name} <Badge>New in this review</Badge>
              </button>
            ))}
            {products.map((p) => (
              <button
                className={secondary}
                key={p.id}
                type="button"
                onClick={() =>
                  onChange(row ? selectProduct(draft, p) : selectManualProduct(draft, p))
                }
              >
                {p.name}
              </button>
            ))}
            {!stagedMatches.length && !products.length && (
              <button type="button" className={secondary} onClick={newProduct}>
                Create new product
              </button>
            )}
          </div>
        </div>
      )}
      {row?.alternatives?.length && (
        <div className={styles.actions}>
          {row.alternatives.map((alt, index) => (
            <button
              className={secondary}
              type="button"
              key={alt.productId}
              onClick={() =>
                onChange(
                  selectProduct(
                    draft,
                    options.products.find((p) => p.id === alt.productId),
                  ),
                )
              }
            >
              {index + 1}. {alt.productName} · {Math.round(Number(alt.confidence) * 100)}%
            </button>
          ))}
        </div>
      )}
      {row?.itemIdentifier && <p className={ui.hint}>Item {row.itemIdentifier}</p>}
      {match && row?.storeItemApproved !== false &&
        (row?.itemSource === 'ApprovedPair' || row?.itemSource === 'ApprovedDescription') && (
        <p className={ui.hint}>You approved this item at this store.</p>
      )}
      {row?.itemSource === 'Flagged' && <p role="alert">You flagged a previous match. Check the product again.</p>}
      {row?.itemSource === 'Ambiguous' && <p role="alert">Previous purchases point to different products.</p>}
      {match && (choice && row?.line.status === 'Pending' || row?.storeItemApproved === false) && (
        <label>
          <input type="checkbox" required={row.line.status === 'Pending' && !clearing} checked={draft.approveStoreItem ?? false}
            onChange={(event) => update({ approveStoreItem: event.target.checked })} />
          {row.line.status === 'Confirmed' ? 'Approve this product at the new store' :
            row.itemSource === 'Identifier' ? 'Confirm new wording for this item number' :
            row.itemSource === 'Description' ? 'Confirm this item number for the familiar wording' :
            'Confirm this product for the receipt item'}
        </label>
      )}
      {draft.needsReview && (
        <label>
          <input type="checkbox" required onChange={() => update({ needsReview: false, priorEdits: [] })} />
          The suggestion changed. I checked my edits against the new match.
          {draft.priorEdits?.length ? ' Previous edits · ' + draft.priorEdits.join(' · ') : ''}
        </label>
      )}
      {pack && row && (
        <div className={styles.stack}>
          {pack.ambiguous && <p role="alert">You’ve bought different case sizes. Choose the size for this purchase.</p>}
          {pack.unitsPerCase != null && pack.requiresChoice && row.printedPerCase != null &&
            Number(row.printedPerCase) !== Number(pack.unitsPerCase) && (
            <p role="alert">Your purchases show {pack.unitsPerCase} per case. This receipt says {row.printedPerCase}. Choose a size.</p>
          )}
          {pack.requiresChoice && (
            <div className={styles.actions}>
              {pack.unitsPerCase != null && (
                <button type="button" className={secondary}
                  onClick={() => update({ format: { unitsPerCase: Number(pack.unitsPerCase) } })}>
                  Use {pack.unitsPerCase} from purchases
                </button>
              )}
              {row.printedPerCase != null && (
                <button type="button" className={secondary}
                  onClick={() => update({ format: { unitsPerCase: Number(row.printedPerCase) } })}>
                  Use {row.printedPerCase} from receipt
                </button>
              )}
            </div>
          )}
          {size != null && Number(draft.quantity) > 0 && (
            <p className={ui.hint}>{row.observedCases} × {size} = {draft.quantity} {stockUnit}
              {approvedSize == null && !draft.format && ' · From your purchases'}</p>
          )}
        </div>
      )}
      {row && (row.observedCases != null || row.printedPerCase != null || row.approvedPerCase != null) && (
        <label className={ui.field}>
          Units per case
          <input
            className={ui.input}
            type="number"
            min="1"
            step="1"
            value={size ?? ''}
            required={!!pack && !clearing}
            onChange={(e) => update({
              format: { unitsPerCase: e.target.value ? Number(e.target.value) : null },
            })}
          />
          <span className={ui.hint}>
            {row.observedCases != null && <span>Purchased cases {row.observedCases} </span>}
            {row.printedPerCase != null && <span>Printed units per case {row.printedPerCase}</span>}
          </span>
        </label>
      )}
      {draft.estimate && (
        <p className={ui.hint}>
          {draft.estimate.weight} {draft.estimate.weightUnit} ≈ {draft.estimate.eachCount}
          {estimateUnit && ' ' + estimateUnit} ·{' '}
          {draft.estimate.source === 'PurchaseHistory'
            ? 'Based on ' + draft.estimate.purchases + (draft.estimate.purchases === 1 ? ' purchase' : ' purchases')
            : draft.estimate.source === 'ConfirmedConversion'
              ? 'Confirmed conversion'
              : 'AI estimate · ' + draft.estimate.confidence + ' confidence'}
        </p>
      )}
      <div className={styles.grid}>
        <div className={ui.field}>
          <label htmlFor={quantityId}>Quantity</label>
          <div className={styles.quantity}>
            <button
              type="button"
              className={ghost}
              disabled={fixedTotal || Number(draft.quantity) <= 1}
              aria-label="Decrease quantity"
              onClick={() => update({ quantity: String(Number(draft.quantity) - 1) })}
            >
              −
            </button>
            <input
              id={quantityId}
              type="number"
              className={ui.input}
              min="0"
              step="any"
              required={!clearing}
              value={draft.quantity}
              readOnly={fixedTotal}
              onChange={(event) => update({ quantity: event.target.value })}
            />
            <button
              type="button"
              className={ghost}
              disabled={fixedTotal}
              aria-label="Increase quantity"
              onClick={() => update({ quantity: String(Number(draft.quantity) + 1) })}
            >
              +
            </button>
          </div>
        </div>
        <Picker
          title="Unit"
          disabled={!!pack || !!draft.breakdown}
          choices={options.units}
          value={draft.unitId}
          onChange={(unitId) => update({ unitId })}
        />
        {!draft.breakdown?.portions && (
          <Picker
            title="Location"
            optional={clearing}
            choices={options.locations}
            value={draft.locationId}
            onChange={(locationId) => update({ locationId })}
          />
        )}
        <label className={ui.field}>
          Price
          <input
            type="number"
            className={ui.input}
            min="0"
            step="any"
            value={draft.price ?? ''}
            onChange={(e) => update({ price: e.target.value || null })}
          />
        </label>
        {!draft.breakdown?.portions && (
          <label className={ui.field}>
            Expiry
            <input
              type="date"
              className={ui.input}
              value={draft.expiryDate ?? ''}
              onChange={(e) => update({ expiryDate: e.target.value || null })}
            />
          </label>
        )}
      </div>
      {clearing && draft.breakdown?.portions && (
        <div className={styles.actions}>
          <p role="alert">Clearing the case size also clears the saved pack locations and dates.</p>
          <button type="button" className={ghost} onClick={() => update({ breakdown: undefined })}>
            Clear pack locations and dates
          </button>
        </div>
      )}
      {!clearing && draft.unitId && draft.locationId && (Number(draft.quantity) > 0 || draft.breakdown) && (
        <PurchaseLots draft={draft} options={options} onChange={update}
          measured={!!row?.measured} cases={row?.observedCases} size={size} caseUnitId={caseUnitFor(row, draft)} />
      )}
    </div>
  );
}

export function PortionSummary({ portions, locations, unit }: {
  portions: PurchasePortion[];
  locations: IntakeOptions['locations'];
  unit?: string;
}) {
  return portions.map((portion, index) => (
    <span key={index}>
      {portion.quantity} {unit} · {locations.find(l => l.id === portion.locationId)?.name}
      {portion.expiryDate && ' · Expires ' + portion.expiryDate}
    </span>
  ));
}

// Match the server's transaction working-set budget before allocating editor rows.
const maxTrackedAllocations = 4096;

function caseUnitFor(row: ReviewRow | undefined, draft: Draft) {
  if (!row?.observedCases || row.measured || !draft.productId) return undefined;
  // A case preview records its stock unit in the baseline even when no pack was learned.
  return draft.pack?.unitId ?? (row.itemSource ? draft.quantityBaseline?.unitId : undefined);
}

function PurchaseLots({ draft, options, onChange, measured, cases, size, caseUnitId }: {
  draft: Draft;
  options: IntakeOptions;
  onChange: (change: Partial<Draft>) => void;
  measured: boolean;
  cases?: number | string | null;
  size?: number | string | null;
  caseUnitId?: string;
}) {
  const saved = draft.breakdown;
  const uniform = cases && size
    ? { saleUnits: Number(cases), packsPerSaleUnit: 1, quantityPerPack: Number(size) }
    : saved?.saleUnits != null ? saved : null;
  const count = uniform ? Number(uniform.saleUnits) * Number(uniform.packsPerSaleUnit) : 0;
  const portion = (quantity: number | string) => ({
    quantity, unitId: draft.unitId, locationId: draft.locationId, expiryDate: draft.expiryDate,
  });
  const portions = saved?.portions;
  const needsPackReview = uniform && saved && (
    Number(saved.quantityPerPack) !== Number(uniform.quantityPerPack) ||
    !!portions && !packsMatch(uniform, portions) ||
    !!caseUnitId && caseUnitId !== draft.unitId
  );
  const setPacks = (saleUnits: number, packsPerSaleUnit: number, quantityPerPack: number) => {
    onChange({
      quantity: Math.round(saleUnits * packsPerSaleUnit * quantityPerPack * 1e6) / 1e6,
      breakdown: { saleUnits, packsPerSaleUnit, quantityPerPack, portions },
    });
  };
  return (
    <div className={styles.stack}>
      {uniform && !cases && (
        <div className={styles.grid}>
          {(['saleUnits', 'packsPerSaleUnit', 'quantityPerPack'] as const).map((key, i) => (
            <label className={ui.field} key={key}>
              {['Purchased units', 'Packs per unit', 'Quantity per pack'][i]}
              <input className={ui.input} type="number" required min={i === 2 ? 0.000001 : 1}
                step={i === 2 ? 0.000001 : 1} value={uniform[key] || ''}
                onChange={event => {
                  const value = { ...uniform, [key]: Number(event.target.value) };
                  setPacks(Number(value.saleUnits), Number(value.packsPerSaleUnit), Number(value.quantityPerPack));
                }} />
            </label>
          ))}
        </div>
      )}
      {uniform && <span className={ui.hint}>{count} {count === 1 ? 'pack' : 'packs'} of {uniform.quantityPerPack}</span>}
      {count > maxTrackedAllocations && <p role="alert">Split this purchase into smaller purchases.</p>}
      {cases && !size && saved && <p role="alert">Choose a case size for this product before saving.</p>}
      {needsPackReview && (
        <p role="alert">
          Review the pack changes before saving.
          {caseUnitId && caseUnitId !== draft.unitId &&
            ' New unit: ' + options.units.find(u => u.id === caseUnitId)?.code + '.'}
          {' '}Apply the changes to the saved locations and dates or use one location.
        </p>
      )}
      {portions?.map((part, index) => (
        <div key={index} className={styles.grid}>
          {!uniform && (
            <label className={ui.field}>
              Portion {index + 1}
              <input className={ui.input} type="number" required min="0.000001" step="0.000001"
                value={part.quantity} onChange={event => onChange({
                  breakdown: { portions: portions.map((p, i) =>
                    i === index ? { ...p, quantity: event.target.value } : p) },
                })} />
            </label>
          )}
          <Picker title={(uniform ? 'Pack ' : 'Portion ') + (index + 1) + ' location'}
            choices={options.locations} value={part.locationId}
            onChange={locationId => onChange({ breakdown: { ...uniform, portions: portions.map((p, i) =>
              i === index ? { ...p, locationId } : p) } })} />
          <label className={ui.field}>
            {uniform ? 'Pack ' : 'Portion '}{index + 1} expiry
            <input className={ui.input} type="date" value={part.expiryDate ?? ''}
              onChange={event => onChange({ breakdown: { ...uniform, portions: portions.map((p, i) =>
                i === index ? { ...p, expiryDate: event.target.value || null } : p) } })} />
          </label>
        </div>
      ))}
      <div className={styles.actions}>
        {!cases && !measured && !saved && (
          <button type="button" className={secondary} onClick={() => setPacks(1, 1, Number(draft.quantity))}>
            Set pack sizes
          </button>
        )}
        {uniform && !portions && Number.isSafeInteger(count) && count > 1 && count <= maxTrackedAllocations && (
          <button type="button" className={secondary} onClick={() => onChange({
            breakdown: { ...uniform, portions: Array.from({ length: count }, () => portion(uniform.quantityPerPack!)) },
          })}>Choose locations by pack</button>
        )}
        {!uniform && !cases && (portions?.length ?? 0) < maxTrackedAllocations && (
          <button type="button" className={secondary} onClick={() => onChange({
            breakdown: { portions: [...(portions ?? [portion(draft.quantity)]), portion('')] },
          })}>{portions ? 'Add portion' : 'Split into known portions'}</button>
        )}
        {uniform && needsPackReview &&
          Number.isSafeInteger(count) && count > 0 && count <= maxTrackedAllocations && (
          <button type="button" className={secondary} onClick={() => {
            const unitId = caseUnitId ?? draft.unitId;
            onChange({
              unitId, quantity: Math.round(count * Number(uniform.quantityPerPack) * 1e6) / 1e6,
              breakdown: { ...uniform, portions: portions && Array.from({ length: count }, (_, index) => ({
                ...(portions[index] ?? portion(uniform.quantityPerPack!)), quantity: uniform.quantityPerPack!, unitId,
              })) },
            });
          }}>Apply pack changes</button>
        )}
        {portions && uniform && <button type="button" className={ghost}
          onClick={() => onChange({ breakdown: { ...uniform, portions: null } })}>Use one location</button>}
        {saved && !cases && <button type="button" className={ghost} onClick={() => onChange({ breakdown: undefined })}>
          Clear breakdown
        </button>}
      </div>
    </div>
  );
}

function packsMatch(breakdown: NonNullable<Draft['breakdown']>, portions: PurchasePortion[]) {
  return portions.length === Number(breakdown.saleUnits) * Number(breakdown.packsPerSaleUnit) &&
    portions.every(part => Number(part.quantity) === Number(breakdown.quantityPerPack));
}

export function complete(draft: Draft, row?: ReviewRow) {
  const portions = draft.breakdown?.portions;
  if (row?.observedCases != null && !row.measured && (draft.createNew || row.itemSource) && !caseSizeFor(row, draft))
    return false;
  const caseUnitId = caseUnitFor(row, draft);
  if (caseUnitId && caseUnitId !== draft.unitId) return false;
  if (draft.breakdown && row?.observedCases != null && !row.measured &&
      (Number(draft.breakdown.saleUnits) !== Number(row.observedCases) ||
       Number(draft.breakdown.packsPerSaleUnit) !== 1 ||
       Number(draft.breakdown.quantityPerPack) !== Number(caseSizeFor(row, draft))))
    return false;
  if (draft.breakdown?.saleUnits != null) {
    const units = Number(draft.breakdown.saleUnits);
    const packs = Number(draft.breakdown.packsPerSaleUnit);
    const count = units * packs;
    if (!Number.isInteger(units) || !Number.isInteger(packs) || units < 1 || packs < 1 ||
        count > maxTrackedAllocations || (portions && !packsMatch(draft.breakdown, portions)) ||
        Math.round(count * Number(draft.breakdown.quantityPerPack) * 1e6) !==
        Math.round(Number(draft.quantity) * 1e6))
      return false;
  }
  if (portions && (portions.some(p => p.unitId !== draft.unitId || !p.locationId || Number(p.quantity) <= 0) ||
      portions.reduce((sum, p) => sum + Math.round(Number(p.quantity) * 1e6), 0) !==
      Math.round(Number(draft.quantity) * 1e6))) return false;
  return Boolean(
    !draft.needsReview && Number(draft.quantity) > 0 &&
    draft.unitId &&
    (portions || draft.locationId) &&
    (draft.createNew
      ? draft.newProductName?.trim() && draft.newProductDefaultUnitId
      : draft.productId),
  );
}
