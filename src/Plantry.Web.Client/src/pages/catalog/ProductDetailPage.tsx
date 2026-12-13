import { useEffect, useState, type FormEvent } from 'react';
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  catalogApi,
  type CatalogExpiryPolicyDto,
  type CatalogProductDetailResponse,
  type CatalogSearchProductDto,
} from '../../api/slice2';
import { ApiError } from '../../api/client';
import {
  Badge,
  Card,
  PageHeader,
  SegmentedControl,
  uiStyles,
} from '../../components/ui/Primitives';
import { SearchableProductPicker } from '../../components/ui/SearchableProductPicker';
import { useToast } from '../../components/ui/ToastContext';
import { UnitOptGroups } from './ProductCreatePage';

type ExpiryMode = 'Default' | 'SetDays' | 'Never' | 'Inherit';

function ExpiryPolicyEditor({
  label,
  idPrefix,
  policy,
  mode,
  days,
  onModeChange,
  onDaysChange,
}: {
  label: string;
  idPrefix: string;
  policy: CatalogExpiryPolicyDto;
  mode: ExpiryMode;
  days: string;
  onModeChange: (m: ExpiryMode) => void;
  onDaysChange: (v: string) => void;
}) {
  const options: Array<{ value: ExpiryMode; label: string }> = policy.isVariant
    ? [
        { value: 'Inherit', label: 'Inherit' },
        { value: 'Default', label: `Household (${policy.householdDays}d)` },
        { value: 'SetDays', label: 'Set days' },
        { value: 'Never', label: 'Never' },
      ]
    : [
        { value: 'Default', label: `Household (${policy.householdDays}d)` },
        { value: 'SetDays', label: 'Set days' },
        { value: 'Never', label: 'Never' },
      ];

  const effectivePreview =
    mode === 'Never'
      ? 'Never expires'
      : mode === 'SetDays'
        ? days.trim() !== ''
          ? `${days} days`
          : 'Enter days'
        : mode === 'Inherit'
          ? policy.inheritedNever
            ? 'Inherited: never expires'
            : `Inherited: ${policy.inheritedDays ?? policy.householdDays} days`
          : `Household default: ${policy.householdDays} days`;

  return (
    <div className={uiStyles.field}>
      <span className={uiStyles.label}>{label}</span>
      <SegmentedControl
        ariaLabel={label}
        value={mode}
        options={options}
        onChange={onModeChange}
      />
      {mode === 'SetDays' && (
        <input
          id={`${idPrefix}-days`}
          type="number"
          min={0}
          max={3650}
          required
          className={uiStyles.input}
          style={{ maxWidth: 160, marginTop: 6 }}
          placeholder="Days"
          value={days}
          onChange={(e) => onDaysChange(e.target.value)}
        />
      )}
      <span className={uiStyles.hint}>Effective: {effectivePreview}</span>
    </div>
  );
}

export function ProductDetailPage() {
  const { id = '' } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const productQuery = useQuery({
    queryKey: ['catalog', 'product', id],
    queryFn: () => catalogApi.getProduct(id),
    enabled: Boolean(id),
  });

  const product = productQuery.data;

  // Core metadata form state
  const [name, setName] = useState('');
  const [defaultUnitId, setDefaultUnitId] = useState('');
  const [categoryId, setCategoryId] = useState('');
  const [defaultLocationId, setDefaultLocationId] = useState('');
  const [defaultDueDays, setDefaultDueDays] = useState('');
  const [afterOpeningDays, setAfterOpeningDays] = useState('');
  const [freezingMode, setFreezingMode] = useState<ExpiryMode>('Default');
  const [freezingDays, setFreezingDays] = useState('');
  const [thawingMode, setThawingMode] = useState<ExpiryMode>('Default');
  const [thawingDays, setThawingDays] = useState('');
  const [trackStock, setTrackStock] = useState(true);
  const [isProduced, setIsProduced] = useState(false);
  const [coreError, setCoreError] = useState<string | null>(null);

  // Variant forms
  const [variantName, setVariantName] = useState('');
  const [variantUnitId, setVariantUnitId] = useState('');
  const [variantCatId, setVariantCatId] = useState('');
  const [variantLocId, setVariantLocId] = useState('');
  const [parentToAttach, setParentToAttach] = useState('');
  const [variantError, setVariantError] = useState<string | null>(null);

  // SKU form
  const [skuLabel, setSkuLabel] = useState('');
  const [skuSizeQty, setSkuSizeQty] = useState('');
  const [skuSizeUnitId, setSkuSizeUnitId] = useState('');
  const [skuError, setSkuError] = useState<string | null>(null);

  // Conversion form
  const [convFromUnitId, setConvFromUnitId] = useState('');
  const [convToUnitId, setConvToUnitId] = useState('');
  const [convFactor, setConvFactor] = useState('');
  const [convError, setConvError] = useState<string | null>(null);

  // Substitution form
  const [subDirection, setSubDirection] = useState<'in' | 'out'>('in');
  const [subOtherProduct, setSubOtherProduct] = useState<CatalogSearchProductDto | null>(null);
  const [subThisQty, setSubThisQty] = useState('1');
  const [subThisUnitId, setSubThisUnitId] = useState('');
  const [subOtherQty, setSubOtherQty] = useState('1');
  const [subOtherUnitId, setSubOtherUnitId] = useState('');
  const [subError, setSubError] = useState<string | null>(null);

  useEffect(() => {
    if (!product) return;
    setName(product.name);
    setDefaultUnitId(product.defaultUnitId);
    setCategoryId(product.categoryId ?? '');
    setDefaultLocationId(product.defaultLocationId ?? '');
    setDefaultDueDays(product.defaultDueDays != null ? String(product.defaultDueDays) : '');
    setAfterOpeningDays(
      product.defaultDueDaysAfterOpening != null ? String(product.defaultDueDaysAfterOpening) : '',
    );
    setFreezingMode(product.freezingPolicy.mode as ExpiryMode);
    setFreezingDays(
      product.freezingPolicy.localDays != null ? String(product.freezingPolicy.localDays) : '',
    );
    setThawingMode(product.thawingPolicy.mode as ExpiryMode);
    setThawingDays(
      product.thawingPolicy.localDays != null ? String(product.thawingPolicy.localDays) : '',
    );
    setTrackStock(product.trackStock);
    setIsProduced(product.isProduced);
    setVariantName(product.name);
    setSubThisUnitId((prev) => prev || product.defaultUnitId);
  }, [product]);

  // Honor hash anchor (e.g. #conversions from Tidy Up deep links)
  useEffect(() => {
    if (!product || !location.hash) return;
    const el = document.getElementById(location.hash.slice(1));
    if (el) el.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }, [product, location.hash]);

  const setUpdated = (updated: CatalogProductDetailResponse) => {
    queryClient.setQueryData(['catalog', 'product', id], updated);
  };

  const updateCoreMutation = useMutation({
    mutationFn: () =>
      catalogApi.updateProduct(id, {
        name: name.trim(),
        defaultUnitId,
        categoryId: categoryId || null,
        defaultLocationId: defaultLocationId || null,
        defaultDueDays: defaultDueDays.trim() === '' ? null : Number(defaultDueDays),
        defaultDueDaysAfterOpening:
          afterOpeningDays.trim() === '' ? null : Number(afterOpeningDays),
        afterFreezingMode: freezingMode,
        defaultDueDaysAfterFreezing:
          freezingMode === 'SetDays' && freezingDays.trim() !== '' ? Number(freezingDays) : null,
        afterThawingMode: thawingMode,
        defaultDueDaysAfterThawing:
          thawingMode === 'SetDays' && thawingDays.trim() !== '' ? Number(thawingDays) : null,
        trackStock,
        isProduced,
      }),
    onSuccess: (updated) => {
      setCoreError(null);
      setUpdated(updated);
      showToast('Product updated.');
    },
    onError: (err) => {
      setCoreError(err instanceof ApiError ? err.message : 'Could not update product.');
    },
  });

  const archiveMutation = useMutation({
    mutationFn: (archive: boolean) =>
      archive ? catalogApi.archiveProduct(id) : catalogApi.unarchiveProduct(id),
    onSuccess: (updated, archive) => {
      setUpdated(updated);
      showToast(archive ? 'Product archived.' : 'Product unarchived.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Action failed.', 'error');
    },
  });

  const addVariantMutation = useMutation({
    mutationFn: () =>
      catalogApi.addVariant(id, {
        name: variantName.trim(),
        defaultUnitId: variantUnitId || null,
        categoryId: variantCatId || null,
        defaultLocationId: variantLocId || null,
      }),
    onSuccess: (created) => {
      setVariantError(null);
      showToast('Variant created.');
      navigate(`/catalog/products/${created.id}`);
    },
    onError: (err) => {
      setVariantError(err instanceof ApiError ? err.message : 'Could not create variant.');
    },
  });

  const makeVariantMutation = useMutation({
    mutationFn: () => catalogApi.makeVariant(id, parentToAttach),
    onSuccess: (updated) => {
      setVariantError(null);
      setParentToAttach('');
      setUpdated(updated);
      showToast('Product made a variant.');
    },
    onError: (err) => {
      setVariantError(err instanceof ApiError ? err.message : 'Could not attach to parent.');
    },
  });

  const detachMutation = useMutation({
    mutationFn: () => catalogApi.detachProduct(id),
    onSuccess: (updated) => {
      setUpdated(updated);
      showToast('Product detached from parent.');
    },
  });

  const addSkuMutation = useMutation({
    mutationFn: () =>
      catalogApi.addSku(id, {
        label: skuLabel.trim(),
        sizeQuantity: skuSizeQty.trim() === '' ? null : Number(skuSizeQty),
        sizeUnitId: skuSizeUnitId || null,
      }),
    onSuccess: (updated) => {
      setSkuLabel('');
      setSkuSizeQty('');
      setSkuSizeUnitId('');
      setSkuError(null);
      setUpdated(updated);
      showToast('SKU added.');
    },
    onError: (err) => {
      setSkuError(err instanceof ApiError ? err.message : 'Could not add SKU.');
    },
  });

  const removeSkuMutation = useMutation({
    mutationFn: (skuId: string) => catalogApi.removeSku(id, skuId),
    onSuccess: (updated) => {
      setUpdated(updated);
      showToast('SKU removed.');
    },
  });

  const addConversionMutation = useMutation({
    mutationFn: () =>
      catalogApi.addConversion(id, {
        fromUnitId: convFromUnitId,
        toUnitId: convToUnitId,
        factor: Number(convFactor),
      }),
    onSuccess: (updated) => {
      setConvFromUnitId('');
      setConvToUnitId('');
      setConvFactor('');
      setConvError(null);
      setUpdated(updated);
      showToast('Conversion added.');
    },
    onError: (err) => {
      setConvError(err instanceof ApiError ? err.message : 'Could not add conversion.');
    },
  });

  const promoteConversionMutation = useMutation({
    mutationFn: (conversionId: string) => catalogApi.promoteConversion(id, conversionId),
    onSuccess: (updated) => {
      setUpdated(updated);
      showToast('Conversion confirmed.');
    },
  });

  const removeConversionMutation = useMutation({
    mutationFn: (conversionId: string) => catalogApi.removeConversion(id, conversionId),
    onSuccess: (updated) => {
      setUpdated(updated);
      showToast('Conversion removed.');
    },
  });

  const addSubstitutionMutation = useMutation({
    mutationFn: () =>
      catalogApi.addSubstitution(id, {
        direction: subDirection,
        otherProductId: subOtherProduct?.id ?? '',
        thisQuantity: Number(subThisQty),
        thisUnitId: subThisUnitId,
        otherQuantity: Number(subOtherQty),
        otherUnitId: subOtherUnitId,
      }),
    onSuccess: (res) => {
      setSubOtherProduct(null);
      setSubThisQty('1');
      setSubOtherQty('1');
      setSubError(null);
      setUpdated(res.product);
      showToast(
        res.replacedExisting
          ? 'Substitution updated — replaced the existing ratio for this pair.'
          : 'Substitution added.',
      );
    },
    onError: (err) => {
      setSubError(err instanceof ApiError ? err.message : 'Could not add substitution.');
    },
  });

  const removeSubstitutionMutation = useMutation({
    mutationFn: (substitutionId: string) => catalogApi.removeSubstitution(id, substitutionId),
    onSuccess: (updated) => {
      setUpdated(updated);
      showToast('Substitution removed.');
    },
  });

  if (productQuery.isLoading) {
    return (
      <div className={uiStyles.page}>
        <Card>
          <p className={uiStyles.hint}>Loading product…</p>
        </Card>
      </div>
    );
  }

  if (productQuery.isError || !product) {
    return (
      <div className={uiStyles.page}>
        <PageHeader backTo="/catalog" backLabel="Catalog" title="Product not found" />
        <div className={uiStyles.errorBanner} role="alert">
          We couldn&apos;t load that product. It may not exist in your household.
        </div>
      </div>
    );
  }

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/catalog"
        backLabel="Catalog"
        eyebrow={product.categoryName ?? 'Uncategorized'}
        title={product.isArchived ? `${product.name} (archived)` : product.name}
        actions={
          <>
            {product.hasPantryStock ? (
              <a
                href={`/Pantry/Products/Detail/${product.id}`}
                className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
              >
                View in pantry →
              </a>
            ) : (
              <span className={uiStyles.hint}>Not in pantry yet</span>
            )}
            {product.isArchived ? (
              <button
                type="button"
                className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
                disabled={archiveMutation.isPending}
                onClick={() => archiveMutation.mutate(false)}
              >
                Unarchive
              </button>
            ) : (
              <button
                type="button"
                className={`${uiStyles.btn} ${uiStyles.btnDanger}`}
                disabled={archiveMutation.isPending}
                onClick={() => {
                  if (window.confirm(`Archive "${product.name}"?`)) {
                    archiveMutation.mutate(true);
                  }
                }}
              >
                Archive
              </button>
            )}
          </>
        }
      />

      {/* Card 1: Core metadata */}
      <Card title="Product details">
        <form
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            setCoreError(null);
            updateCoreMutation.mutate();
          }}
          className={uiStyles.cardBody}
          style={{ padding: 0 }}
        >
          {coreError && (
            <div className={uiStyles.errorBanner} role="alert">
              {coreError}
            </div>
          )}

          <div className={uiStyles.formGrid}>
            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="pd-name">
                Name
              </label>
              <input
                id="pd-name"
                className={uiStyles.input}
                maxLength={200}
                required
                value={name}
                onChange={(e) => setName(e.target.value)}
              />
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="pd-unit">
                Default unit
              </label>
              <select
                id="pd-unit"
                className={uiStyles.select}
                required
                value={defaultUnitId}
                onChange={(e) => setDefaultUnitId(e.target.value)}
              >
                <UnitOptGroups units={product.units} />
              </select>
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="pd-cat">
                Category
              </label>
              <select
                id="pd-cat"
                className={uiStyles.select}
                value={categoryId}
                onChange={(e) => setCategoryId(e.target.value)}
              >
                <option value="">None</option>
                {product.categoryOptions.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.name}
                  </option>
                ))}
              </select>
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="pd-loc">
                Default location
              </label>
              <select
                id="pd-loc"
                className={uiStyles.select}
                value={defaultLocationId}
                onChange={(e) => setDefaultLocationId(e.target.value)}
              >
                <option value="">None</option>
                {product.locationOptions.map((l) => (
                  <option key={l.id} value={l.id}>
                    {l.name}
                  </option>
                ))}
              </select>
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="pd-due">
                Default expiry (days)
              </label>
              <input
                id="pd-due"
                type="number"
                min={0}
                max={3650}
                className={uiStyles.input}
                value={defaultDueDays}
                onChange={(e) => setDefaultDueDays(e.target.value)}
              />
            </div>

            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="pd-open">
                Expiry after opening (days)
              </label>
              <input
                id="pd-open"
                type="number"
                min={0}
                max={3650}
                className={uiStyles.input}
                value={afterOpeningDays}
                onChange={(e) => setAfterOpeningDays(e.target.value)}
              />
            </div>
          </div>

          <div className={uiStyles.formGrid}>
            <ExpiryPolicyEditor
              label="Expiry after freezing"
              idPrefix="pd-freeze"
              policy={product.freezingPolicy}
              mode={freezingMode}
              days={freezingDays}
              onModeChange={setFreezingMode}
              onDaysChange={setFreezingDays}
            />
            <ExpiryPolicyEditor
              label="Expiry after thawing"
              idPrefix="pd-thaw"
              policy={product.thawingPolicy}
              mode={thawingMode}
              days={thawingDays}
              onModeChange={setThawingMode}
              onDaysChange={setThawingDays}
            />
          </div>

          {!product.isParent && (
            <div className={uiStyles.formGrid}>
              <label className={uiStyles.checkboxRow}>
                <input
                  type="checkbox"
                  checked={trackStock}
                  onChange={(e) => setTrackStock(e.target.checked)}
                />
                <span>
                  <strong>Track stock</strong>
                  <br />
                  <span className={uiStyles.hint}>
                    Off treats this product as an always-available staple.
                  </span>
                </span>
              </label>

              <label className={uiStyles.checkboxRow}>
                <input
                  type="checkbox"
                  checked={isProduced}
                  onChange={(e) => setIsProduced(e.target.checked)}
                />
                <span>
                  <strong>Homemade (not a restock suggestion)</strong>
                  <br />
                  <span className={uiStyles.hint}>
                    Made at home rather than bought — never surfaced as a low-stock restock item.
                  </span>
                </span>
              </label>
            </div>
          )}

          <div>
            <button
              type="submit"
              className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
              disabled={updateCoreMutation.isPending}
            >
              {updateCoreMutation.isPending ? 'Saving…' : 'Save product'}
            </button>
          </div>
        </form>
      </Card>

      {/* Card 2: Parent / variant group */}
      <Card title="Parent & variants">
        {variantError && (
          <div className={uiStyles.errorBanner} role="alert">
            {variantError}
          </div>
        )}

        {product.isVariant && product.parentProductId ? (
          <div className={uiStyles.rowTrailing} style={{ justifyContent: 'space-between' }}>
            <p className={uiStyles.pageSubtitle}>
              Variant of{' '}
              <Link to={`/catalog/products/${product.parentProductId}`}>
                <strong>{product.parentName}</strong>
              </Link>
            </p>
            <button
              type="button"
              className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
              disabled={detachMutation.isPending}
              onClick={() => detachMutation.mutate()}
            >
              Detach from parent
            </button>
          </div>
        ) : (
          <>
            {product.variants.length > 0 ? (
              <>
                <p className={uiStyles.hint}>
                  This product groups the following variants — it cannot itself hold stock.
                </p>
                <ul className={uiStyles.rowList}>
                  {product.variants.map((v) => (
                    <li key={v.id} className={uiStyles.rowItem} style={{ paddingInline: 0 }}>
                      <Link to={`/catalog/products/${v.id}`} className={uiStyles.rowPrimary}>
                        {v.name} →
                      </Link>
                    </li>
                  ))}
                </ul>
              </>
            ) : (
              <p className={uiStyles.hint}>
                Standalone product — not part of a parent/variant group.
              </p>
            )}

            <form
              onSubmit={(e: FormEvent) => {
                e.preventDefault();
                setVariantError(null);
                addVariantMutation.mutate();
              }}
              className={uiStyles.cardBody}
              style={{ padding: 0 }}
            >
              <div className={uiStyles.inlineForm}>
                <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`}>
                  <label className={uiStyles.label} htmlFor="var-name">
                    Add a variant
                  </label>
                  <input
                    id="var-name"
                    className={uiStyles.input}
                    maxLength={200}
                    required
                    value={variantName}
                    onChange={(e) => setVariantName(e.target.value)}
                  />
                </div>
                <button
                  type="submit"
                  className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
                  disabled={addVariantMutation.isPending}
                >
                  {addVariantMutation.isPending ? 'Creating…' : 'Add variant'}
                </button>
              </div>
              <details>
                <summary className={uiStyles.hint} style={{ cursor: 'pointer' }}>
                  Override inherited defaults (optional)
                </summary>
                <div className={uiStyles.formGrid} style={{ marginTop: 10 }}>
                  <div className={uiStyles.field}>
                    <label className={uiStyles.label} htmlFor="var-unit">
                      Default unit override
                    </label>
                    <select
                      id="var-unit"
                      className={uiStyles.select}
                      value={variantUnitId}
                      onChange={(e) => setVariantUnitId(e.target.value)}
                    >
                      <option value="">Inherit from parent</option>
                      <UnitOptGroups units={product.units} />
                    </select>
                  </div>
                  <div className={uiStyles.field}>
                    <label className={uiStyles.label} htmlFor="var-cat">
                      Category override
                    </label>
                    <select
                      id="var-cat"
                      className={uiStyles.select}
                      value={variantCatId}
                      onChange={(e) => setVariantCatId(e.target.value)}
                    >
                      <option value="">Inherit from parent</option>
                      {product.categoryOptions
                        .filter((c) => !c.isArchived)
                        .map((c) => (
                          <option key={c.id} value={c.id}>
                            {c.name}
                          </option>
                        ))}
                    </select>
                  </div>
                  <div className={uiStyles.field}>
                    <label className={uiStyles.label} htmlFor="var-loc">
                      Location override
                    </label>
                    <select
                      id="var-loc"
                      className={uiStyles.select}
                      value={variantLocId}
                      onChange={(e) => setVariantLocId(e.target.value)}
                    >
                      <option value="">Inherit from parent</option>
                      {product.locationOptions
                        .filter((l) => !l.isArchived)
                        .map((l) => (
                          <option key={l.id} value={l.id}>
                            {l.name}
                          </option>
                        ))}
                    </select>
                  </div>
                </div>
              </details>
            </form>

            {!product.isParent && product.parentOptions.length > 0 && (
              <form
                onSubmit={(e: FormEvent) => {
                  e.preventDefault();
                  setVariantError(null);
                  makeVariantMutation.mutate();
                }}
                className={uiStyles.inlineForm}
              >
                <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`}>
                  <label className={uiStyles.label} htmlFor="make-var-parent">
                    Or attach as a variant of an existing product
                  </label>
                  <select
                    id="make-var-parent"
                    className={uiStyles.select}
                    value={parentToAttach}
                    onChange={(e) => setParentToAttach(e.target.value)}
                  >
                    <option value="">Select parent product…</option>
                    {product.parentOptions.map((p) => (
                      <option key={p.id} value={p.id}>
                        {p.name}
                      </option>
                    ))}
                  </select>
                </div>
                <button
                  type="submit"
                  className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
                  disabled={!parentToAttach || makeVariantMutation.isPending}
                >
                  Make variant
                </button>
              </form>
            )}
          </>
        )}
      </Card>

      {/* Card 3: SKUs */}
      <Card title="SKUs" badge={<Badge>{product.skus.length}</Badge>}>
        {product.skus.length > 0 && (
          <ul className={uiStyles.rowList}>
            {product.skus.map((sku) => (
              <li key={sku.id} className={uiStyles.rowItem} style={{ paddingInline: 0 }}>
                <div className={uiStyles.rowMain}>
                  <span className={uiStyles.rowPrimary}>{sku.label}</span>
                  <span className={uiStyles.rowSecondary}>
                    {sku.sizeQuantity != null
                      ? `${Number(sku.sizeQuantity)} ${sku.sizeUnitCode ?? ''}`.trim()
                      : 'No declared size'}
                  </span>
                </div>
                <button
                  type="button"
                  className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                  disabled={removeSkuMutation.isPending}
                  onClick={() => removeSkuMutation.mutate(sku.id)}
                >
                  Remove
                </button>
              </li>
            ))}
          </ul>
        )}

        {skuError && (
          <div className={uiStyles.errorBanner} role="alert">
            {skuError}
          </div>
        )}

        <form
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            setSkuError(null);
            addSkuMutation.mutate();
          }}
          className={uiStyles.inlineForm}
        >
          <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`}>
            <label className={uiStyles.label} htmlFor="sku-label">
              SKU label
            </label>
            <input
              id="sku-label"
              className={uiStyles.input}
              maxLength={200}
              required
              placeholder="e.g. Kirkland 1L Carton"
              value={skuLabel}
              onChange={(e) => setSkuLabel(e.target.value)}
            />
          </div>
          <div className={uiStyles.field} style={{ width: 120 }}>
            <label className={uiStyles.label} htmlFor="sku-qty">
              Size
            </label>
            <input
              id="sku-qty"
              type="number"
              step="any"
              min="0.000001"
              className={uiStyles.input}
              placeholder="Optional"
              value={skuSizeQty}
              onChange={(e) => setSkuSizeQty(e.target.value)}
            />
          </div>
          <div className={uiStyles.field} style={{ width: 160 }}>
            <label className={uiStyles.label} htmlFor="sku-unit">
              Size unit
            </label>
            <select
              id="sku-unit"
              className={uiStyles.select}
              value={skuSizeUnitId}
              onChange={(e) => setSkuSizeUnitId(e.target.value)}
            >
              <option value="">None</option>
              <UnitOptGroups units={product.units} />
            </select>
          </div>
          <button
            type="submit"
            className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
            disabled={addSkuMutation.isPending}
          >
            Add SKU
          </button>
        </form>
      </Card>

      {/* Card 4: Unit conversions */}
      <Card
        id="conversions"
        title="Unit conversions"
        badge={<Badge>{product.conversions.length}</Badge>}
      >
        {product.conversions.length > 0 && (
          <ul className={uiStyles.rowList}>
            {product.conversions.map((conv) => (
              <li key={conv.id} className={uiStyles.rowItem} style={{ paddingInline: 0 }}>
                <div className={uiStyles.rowMain}>
                  <span className={`${uiStyles.rowPrimary} ${uiStyles.mono}`}>
                    1 {conv.fromUnitCode} = {parseFloat(Number(conv.factor).toFixed(6))}{' '}
                    {conv.toUnitCode}
                    {conv.isAiSuggested && <Badge tone="info">AI-suggested</Badge>}
                  </span>
                </div>
                <div className={uiStyles.rowTrailing}>
                  {conv.isAiSuggested && (
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                      disabled={promoteConversionMutation.isPending}
                      onClick={() => promoteConversionMutation.mutate(conv.id)}
                    >
                      Confirm
                    </button>
                  )}
                  <button
                    type="button"
                    className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                    disabled={removeConversionMutation.isPending}
                    onClick={() => removeConversionMutation.mutate(conv.id)}
                  >
                    Remove
                  </button>
                </div>
              </li>
            ))}
          </ul>
        )}

        {convError && (
          <div className={uiStyles.errorBanner} role="alert">
            {convError}
          </div>
        )}

        <form
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            setConvError(null);
            addConversionMutation.mutate();
          }}
          className={uiStyles.inlineForm}
        >
          <div className={uiStyles.field} style={{ width: 170 }}>
            <label className={uiStyles.label} htmlFor="conv-from">
              1 from unit
            </label>
            <select
              id="conv-from"
              className={uiStyles.select}
              required
              value={convFromUnitId}
              onChange={(e) => setConvFromUnitId(e.target.value)}
            >
              <option value="">Select…</option>
              <UnitOptGroups units={product.units} />
            </select>
          </div>
          <div className={uiStyles.field} style={{ width: 120 }}>
            <label className={uiStyles.label} htmlFor="conv-factor">
              Equals
            </label>
            <input
              id="conv-factor"
              type="number"
              step="any"
              min="0.000001"
              required
              className={uiStyles.input}
              placeholder="e.g. 240"
              value={convFactor}
              onChange={(e) => setConvFactor(e.target.value)}
            />
          </div>
          <div className={uiStyles.field} style={{ width: 170 }}>
            <label className={uiStyles.label} htmlFor="conv-to">
              To unit
            </label>
            <select
              id="conv-to"
              className={uiStyles.select}
              required
              value={convToUnitId}
              onChange={(e) => setConvToUnitId(e.target.value)}
            >
              <option value="">Select…</option>
              <UnitOptGroups units={product.units} />
            </select>
          </div>
          <button
            type="submit"
            className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
            disabled={addConversionMutation.isPending}
          >
            Add conversion
          </button>
        </form>
      </Card>

      {/* Card 5: Substitutions */}
      <Card
        id="substitutions"
        title="Substitutions"
        subtitle="Products that can stand in for this one (or that this product can satisfy) while cooking."
        badge={<Badge>{product.substitutions.length}</Badge>}
      >
        {product.substitutions.length > 0 ? (
          <ul className={uiStyles.rowList}>
            {product.substitutions.map((sub) => (
              <li key={sub.id} className={uiStyles.rowItem} style={{ paddingInline: 0 }}>
                <div className={uiStyles.rowMain}>
                  <span className={uiStyles.rowPrimary}>{sub.primaryText}</span>
                  <span className={uiStyles.rowSecondary}>{sub.ratioText}</span>
                </div>
                <button
                  type="button"
                  className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                  disabled={removeSubstitutionMutation.isPending}
                  onClick={() => {
                    if (window.confirm('Remove this substitution?')) {
                      removeSubstitutionMutation.mutate(sub.id);
                    }
                  }}
                >
                  Remove
                </button>
              </li>
            ))}
          </ul>
        ) : (
          <p className={uiStyles.hint}>No substitutions defined yet.</p>
        )}

        {subError && (
          <div className={uiStyles.errorBanner} role="alert">
            {subError}
          </div>
        )}

        <form
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            setSubError(null);
            if (!subOtherProduct) {
              setSubError('Select the other product.');
              return;
            }
            addSubstitutionMutation.mutate();
          }}
          className={uiStyles.cardBody}
          style={{ padding: 0 }}
        >
          <div className={uiStyles.formGrid}>
            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="sub-dir">
                Direction
              </label>
              <select
                id="sub-dir"
                className={uiStyles.select}
                value={subDirection}
                onChange={(e) => setSubDirection(e.target.value as 'in' | 'out')}
              >
                <option value="in">Other product satisfies this</option>
                <option value="out">This product stands in for other</option>
              </select>
            </div>

            <SearchableProductPicker
              id="sub-other-product"
              label="Other product"
              excludeId={product.id}
              mode="contains"
              selectedId={subOtherProduct?.id ?? ''}
              selectedName={subOtherProduct?.name ?? ''}
              onSelect={(picked) => {
                setSubOtherProduct(picked);
                if (picked) setSubOtherUnitId(picked.defaultUnitId);
              }}
            />
          </div>

          <div className={uiStyles.inlineForm}>
            <div className={uiStyles.field} style={{ width: 100 }}>
              <label className={uiStyles.label} htmlFor="sub-this-qty">
                This qty
              </label>
              <input
                id="sub-this-qty"
                type="number"
                step="any"
                min="0.000001"
                required
                className={uiStyles.input}
                value={subThisQty}
                onChange={(e) => setSubThisQty(e.target.value)}
              />
            </div>
            <div className={uiStyles.field} style={{ width: 150 }}>
              <label className={uiStyles.label} htmlFor="sub-this-unit">
                This unit
              </label>
              <select
                id="sub-this-unit"
                className={uiStyles.select}
                required
                value={subThisUnitId}
                onChange={(e) => setSubThisUnitId(e.target.value)}
              >
                <UnitOptGroups units={product.units} />
              </select>
            </div>
            <div className={uiStyles.field} style={{ width: 100 }}>
              <label className={uiStyles.label} htmlFor="sub-other-qty">
                Other qty
              </label>
              <input
                id="sub-other-qty"
                type="number"
                step="any"
                min="0.000001"
                required
                className={uiStyles.input}
                value={subOtherQty}
                onChange={(e) => setSubOtherQty(e.target.value)}
              />
            </div>
            <div className={uiStyles.field} style={{ width: 150 }}>
              <label className={uiStyles.label} htmlFor="sub-other-unit">
                Other unit
              </label>
              <select
                id="sub-other-unit"
                className={uiStyles.select}
                required
                value={subOtherUnitId}
                onChange={(e) => setSubOtherUnitId(e.target.value)}
              >
                <option value="">Select…</option>
                <UnitOptGroups units={product.units} />
              </select>
            </div>
            <button
              type="submit"
              className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
              disabled={addSubstitutionMutation.isPending}
            >
              Add substitution
            </button>
          </div>
        </form>
      </Card>
    </div>
  );
}
