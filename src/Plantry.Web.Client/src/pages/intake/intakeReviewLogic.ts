import type { PurchaseLine, ReviewRow, StagedProduct, IntakeOptions } from '../../api/slice6';

export type Draft = PurchaseLine & {
  skuId: string | null;
  stagedProductId: string | null;
  createNew: boolean;
  quantityEntered?: boolean;
  quantityBaseline?: Pick<PurchaseLine, 'quantity' | 'unitId'> & { deliberate?: boolean };
  basisToken?: string | null;
  estimate?: ReviewRow['estimate'];
  format?: { unitsPerCase: number | null };
};

export function differsFromBaseline(draft: Draft) {
  const baseline = draft.quantityBaseline;
  return !baseline ||
    Number(draft.quantity) !== Number(baseline.quantity) ||
    draft.unitId !== baseline.unitId;
}

export function draftFor(row?: ReviewRow): Draft {
  const line = row?.line;
  const prefill = row?.prefill;
  return {
    productId: prefill?.productId ?? null,
    createNew: line?.isNewProduct ?? false,
    newProductName: line?.newProductName ?? null,
    newProductCategoryId: line?.newProductCategoryId ?? null,
    newProductDefaultUnitId: line?.newProductDefaultUnitId ?? null,
    newProductDefaultLocationId: line?.newProductDefaultLocationId ?? null,
    stagedProductId: line?.stagedProductId ?? null,
    skuId: prefill?.skuId ?? null,
    quantity: prefill?.quantity ?? (line ? '' : 1),
    quantityBaseline: prefill && {
      quantity: prefill.quantity ?? '',
      unitId: prefill.unitId ?? '',
      deliberate: row?.quantityEntered === true,
    },
    estimate: row?.estimate,
    format: row?.approvedPerCase == null ? undefined : { unitsPerCase: Number(row.approvedPerCase) },
    unitId: prefill?.unitId ?? '',
    locationId: prefill?.locationId ?? '',
    expiryDate: prefill?.expiry ?? null,
    price: prefill?.price ?? null,
  };
}

export function selectProduct(draft: Draft, product?: IntakeOptions['products'][number]): Draft {
  return {
    ...draft,
    productId: product?.id ?? null,
    createNew: false,
    newProductName: null,
    newProductCategoryId: null,
    newProductDefaultUnitId: null,
    newProductDefaultLocationId: null,
    skuId: null,
    stagedProductId: null,
    unitId: draft.unitId || product?.defaults.unitId || '',
    locationId: draft.locationId || product?.defaults.locationId || '',
    expiryDate: draft.expiryDate ?? product?.defaults.expiry ?? null,
  };
}

export function selectManualProduct(
  draft: Draft,
  product: IntakeOptions['products'][number],
): Draft {
  return {
    ...selectProduct(draft, product),
    unitId: product.defaults.unitId ?? draft.unitId,
    locationId: product.defaults.locationId ?? draft.locationId,
    expiryDate: product.defaults.expiry,
  };
}

export function selectStaged(draft: Draft, product: StagedProduct): Draft {
  return {
    ...draft,
    productId: null,
    skuId: null,
    createNew: true,
    stagedProductId: product.id,
    newProductName: product.name,
    newProductCategoryId: product.categoryId,
    newProductDefaultUnitId: product.defaultUnitId,
    newProductDefaultLocationId: product.defaultLocationId,
    // The staged product's default location is catalog metadata. Each lot needs its own location.
    unitId: draft.unitId || product.defaultUnitId,
  };
}

// Bulk eligibility uses only the server prefill, never unsaved changes made in the editor.
export function section(row: ReviewRow, demoted: boolean) {
  const { line, prefill } = row;
  if (line.status === 'Dismissed') return 'skipped';
  if (line.status === 'Confirmed' || line.status === 'Committed') return 'confirmed';
  return !demoted &&
    line.confidence === 'High' &&
    !row.requiresIndividualReview &&
    prefill.productId &&
    Number(prefill.quantity) > 0 &&
    prefill.unitId &&
    prefill.locationId
    ? 'sure'
    : 'needs';
}

export function sumPrices(rows: ReviewRow[]) {
  return (
    rows.reduce(
      (total, { line }) => total + Math.round(Number(line.price ?? line.suggestedPrice ?? 0) * 100),
      0,
    ) / 100
  );
}
