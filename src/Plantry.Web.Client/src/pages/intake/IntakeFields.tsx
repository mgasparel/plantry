import { useId, useState } from 'react';
import type { IntakeOptions, ReviewRow, StagedProduct } from '../../api/slice6';
import { Badge, SegmentedControl, uiStyles as ui } from '../../components/ui/Primitives';
import { differsFromBaseline, selectManualProduct, selectProduct, selectStaged, type Draft } from './intakeReviewLogic';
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
}: {
  title: string;
  choices: Choice[];
  value: string | null;
  onChange: (value: string) => void;
  optional?: boolean;
}) {
  return (
    <label className={ui.field}>
      <span>{title}</span>
      <select
        className={ui.select}
        required={!optional}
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
  const update = (change: Partial<Draft>) => {
    const next = { ...draft, ...change };
    if (row && (change.quantity !== undefined || draft.quantityEntered))
      next.quantityEntered = differsFromBaseline(next);
    onChange(next);
  };
  const product = options.products.find((p) => p.id === draft.productId);
  // Older estimates lack a unit id. Use the original match, never the editable unit.
  const estimateUnitId = draft.estimate?.unitId ??
    options.products.find((p) => p.id === row?.prefill.productId)?.defaults.unitId;
  const estimateUnit = options.units.find((u) => u.id === estimateUnitId)?.code;
  const newProduct = () =>
    onChange({
      ...selectProduct(draft),
      createNew: true,
      newProductName: search.trim() || row?.prefill.productName || row?.line.receiptText || '',
      newProductDefaultUnitId: draft.unitId || null,
    });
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
      {row && (row.observedCases != null || row.printedPerCase != null || row.approvedPerCase != null) && (
        <label className={ui.field}>
          Units per case
          <input
            className={ui.input}
            type="number"
            min="1"
            step="1"
            value={(draft.format ? draft.format.unitsPerCase : row.approvedPerCase) ?? ''}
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
              disabled={Number(draft.quantity) <= 1}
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
              required
              value={draft.quantity}
              onChange={(event) => update({ quantity: event.target.value })}
            />
            <button
              type="button"
              className={ghost}
              aria-label="Increase quantity"
              onClick={() => update({ quantity: String(Number(draft.quantity) + 1) })}
            >
              +
            </button>
          </div>
        </div>
        <Picker
          title="Unit"
          choices={options.units}
          value={draft.unitId}
          onChange={(unitId) => update({ unitId })}
        />
        <Picker
          title="Location"
          choices={options.locations}
          value={draft.locationId}
          onChange={(locationId) => update({ locationId })}
        />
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
        <label className={ui.field}>
          Expiry
          <input
            type="date"
            className={ui.input}
            value={draft.expiryDate ?? ''}
            onChange={(e) => update({ expiryDate: e.target.value || null })}
          />
        </label>
      </div>
    </div>
  );
}

export function complete(draft: Draft) {
  return Boolean(
    Number(draft.quantity) > 0 &&
    draft.unitId &&
    draft.locationId &&
    (draft.createNew
      ? draft.newProductName?.trim() && draft.newProductDefaultUnitId
      : draft.productId),
  );
}
