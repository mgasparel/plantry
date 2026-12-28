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
  pack?: ReviewRow['pack'];
  approveStoreItem?: boolean;
  needsReview?: boolean;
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
    pack: row?.pack,
    unitId: prefill?.unitId ?? '',
    locationId: prefill?.locationId ?? '',
    expiryDate: prefill?.expiry ?? null,
    price: prefill?.price ?? null,
  };
}

// Rebase only explicit edits after a saved review change. Never copy an untouched estimate
// onto a different product. Keep conflicting edits visible until the reviewer checks them.
export function rebaseDraft(previous: ReviewRow, next: ReviewRow, draft: Draft, changedStore = false): Draft {
  const before = draftFor(previous);
  const fresh = draftFor(next);
  const productEdited = draft.productId !== before.productId || draft.createNew !== before.createNew ||
    draft.stagedProductId !== before.stagedProductId;
  const changedBasis = before.productId !== fresh.productId ||
    before.quantity !== fresh.quantity || before.unitId !== fresh.unitId ||
    before.pack?.unitsPerCase !== fresh.pack?.unitsPerCase || previous.itemSource !== next.itemSource;
  const result = { ...fresh };
  if (!changedStore && !changedBasis) result.approveStoreItem = draft.approveStoreItem;
  for (const field of ['locationId', 'expiryDate', 'price'] as const) {
    if (draft[field] !== before[field]) Object.assign(result, { [field]: draft[field] });
  }
  if (productEdited) {
    Object.assign(result, {
      productId: draft.productId, createNew: draft.createNew, stagedProductId: draft.stagedProductId,
      newProductName: draft.newProductName, newProductCategoryId: draft.newProductCategoryId,
      newProductDefaultLocationId: draft.newProductDefaultLocationId,
      newProductDefaultUnitId: draft.newProductDefaultUnitId, skuId: draft.skuId,
      unitId: draft.unitId, estimate: draft.estimate, pack: draft.pack,
      quantity: draft.quantity, quantityBaseline: draft.quantityBaseline, basisToken: draft.basisToken,
    });
  }
  if (draft.skuId !== before.skuId) result.skuId = draft.skuId;
  if (draft.quantityEntered || draft.format || draft.unitId !== before.unitId) {
    result.quantity = draft.quantity;
    result.unitId = draft.unitId;
    result.format = draft.format;
    result.quantityEntered = draft.quantityEntered;
  }
  result.needsReview = draft.needsReview || changedBasis &&
    (productEdited || !!draft.format || !!draft.quantityEntered || draft.unitId !== before.unitId);
  return result;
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
