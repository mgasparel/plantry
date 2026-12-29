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
  priorEdits?: string[];
  previewPending?: boolean;
  previewError?: Error;
  edited?: Partial<Record<keyof PurchaseLine | 'skuId', true>>;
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
    breakdown: row?.breakdown,
    unitId: prefill?.unitId ?? '',
    locationId: prefill?.locationId ?? '',
    expiryDate: prefill?.expiry ?? null,
    price: prefill?.price ?? null,
  };
}

// Rebase only explicit edits after a saved review change. Never copy an untouched estimate
// onto a different product. Keep conflicting edits visible until the reviewer checks them.
export function rebaseDraft(previous: ReviewRow, next: ReviewRow, draft: Draft, changedStore = false,
  products: IntakeOptions['products'] = []): Draft {
  const before = draftFor(previous);
  const fresh = draftFor(next);
  const productEdited = draft.productId !== before.productId || draft.createNew !== before.createNew ||
    draft.stagedProductId !== before.stagedProductId;
  const changedProduct = before.productId !== fresh.productId || before.stagedProductId !== fresh.stagedProductId;
  const changedBasis = changedProduct || before.quantity !== fresh.quantity || before.unitId !== fresh.unitId ||
    before.pack?.unitsPerCase !== fresh.pack?.unitsPerCase || previous.itemSource !== next.itemSource;
  const result = { ...fresh, edited: draft.edited };
  const edited = (field: keyof PurchaseLine | 'skuId') =>
    draft.edited ? draft.edited[field] === true : draft[field] !== before[field];
  for (const field of ['locationId', 'expiryDate', 'price', 'newProductName', 'newProductCategoryId',
    'newProductDefaultLocationId', 'newProductDefaultUnitId'] as const) {
    if (edited(field) || productEdited && field.startsWith('newProduct'))
      Object.assign(result, { [field]: draft[field] });
  }
  if (!changedStore && !changedBasis) result.approveStoreItem = draft.approveStoreItem;
  if (productEdited) {
    const product = products.find((p) => p.id === draft.productId);
    Object.assign(result, {
      productId: draft.productId, createNew: draft.createNew, stagedProductId: draft.stagedProductId,
      locationId: edited('locationId') || !product ? draft.locationId : product.defaults.locationId ?? '',
      expiryDate: edited('expiryDate') || !product ? draft.expiryDate : product.defaults.expiry,
      unitId: draft.unitId, estimate: draft.estimate, pack: draft.pack,
      quantity: draft.quantity, quantityBaseline: draft.quantityBaseline, basisToken: draft.basisToken,
    });
  }
  const priorEdits = [...(draft.priorEdits ?? [])];
  const keepBreakdown = draft.breakdown && (edited('breakdown') || changedBasis || productEdited);
  if (keepBreakdown) {
    result.breakdown = draft.breakdown;
    result.unitId = draft.unitId;
    result.quantity = draft.quantity;
    result.locationId = draft.locationId;
    result.expiryDate = draft.expiryDate;
    result.edited = { ...draft.edited, breakdown: true };
  }
  if (changedProduct && !productEdited) {
    // The former product's format, unit and SKU cannot become defaults on a different product.
    if (draft.format) priorEdits.push(draft.format.unitsPerCase == null
      ? 'Cleared case size' : draft.format.unitsPerCase + ' units per case');
    if (edited('unitId')) priorEdits.push('Changed unit');
    if (edited('skuId')) priorEdits.push('Changed pack selection');
    if (draft.quantityEntered) priorEdits.push('Quantity ' + draft.quantity);
  } else {
    result.previewPending = draft.previewPending;
    result.previewError = draft.previewError;
    if (edited('skuId')) result.skuId = draft.skuId;
    if (edited('breakdown')) result.breakdown = draft.breakdown;
    if (edited('unitId')) result.unitId = draft.unitId;
    if (draft.format) {
      result.format = draft.format;
      result.quantity = draft.quantity;
    }
    if (draft.quantityEntered) {
      result.quantity = draft.quantity;
      result.quantityEntered = differsFromBaseline(result);
    }
  }
  result.priorEdits = priorEdits;
  result.needsReview = draft.needsReview || changedBasis &&
    (productEdited || !!draft.format || !!draft.quantityEntered || !!edited('unitId') || !!edited('skuId') ||
      !!edited('breakdown') || !!keepBreakdown);
  return result;
}

export function selectProduct(draft: Draft, product?: IntakeOptions['products'][number]): Draft {
  return {
    ...draft,
    productId: product?.id ?? null,
    edited: draft.edited ?? {},
    createNew: false,
    newProductName: null,
    newProductCategoryId: null,
    newProductDefaultUnitId: null,
    newProductDefaultLocationId: null,
    skuId: null,
    stagedProductId: null,
    unitId: draft.unitId || product?.defaults.unitId || '',
    locationId: draft.breakdown || draft.edited?.locationId ? draft.locationId : product?.defaults.locationId ?? '',
    expiryDate: draft.breakdown || draft.edited?.expiryDate ? draft.expiryDate : product?.defaults.expiry ?? null,
  };
}

export function selectManualProduct(
  draft: Draft,
  product: IntakeOptions['products'][number],
): Draft {
  if (draft.breakdown) return selectProduct(draft, product);
  return {
    ...selectProduct(draft, product),
    unitId: product.defaults.unitId ?? draft.unitId,
    locationId: product.defaults.locationId ?? draft.locationId,
    expiryDate: product.defaults.expiry,
  };
}

export function selectNewProduct(draft: Draft, row: ReviewRow | undefined, name: string): Draft {
  const saved = row?.line.isNewProduct ? row.line : undefined;
  return {
    ...selectProduct(draft),
    createNew: true,
    newProductName: name,
    newProductCategoryId: saved?.newProductCategoryId ?? null,
    newProductDefaultUnitId: saved?.newProductDefaultUnitId ?? (draft.unitId || null),
    newProductDefaultLocationId: saved?.newProductDefaultLocationId ?? null,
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

// Keep a reviewed size available to the spelling editor. A replacement staged id
// needs its own explicit size, even if it has the same defaults.
export function approvedSizeFor(row: ReviewRow | undefined, draft: Draft) {
  if (!row || row.prefill.productId !== draft.productId ||
      row.prefill.skuId !== draft.skuId || row.prefill.unitId !== draft.unitId ||
      row.line.isNewProduct !== draft.createNew)
    return null;
  if ((row.line.stagedProductId ?? null) !== draft.stagedProductId &&
      (!draft.createNew || draft.stagedProductId ||
       row.line.newProductDefaultUnitId !== draft.newProductDefaultUnitId ||
       (row.line.newProductDefaultLocationId ?? null) !== draft.newProductDefaultLocationId ||
       row.line.newProductCategoryId !== draft.newProductCategoryId))
    return null;
  return row.approvedPerCase;
}

export function caseSizeFor(row: ReviewRow | undefined, draft: Draft) {
  if (draft.format) return draft.format.unitsPerCase;
  return approvedSizeFor(row, draft) ?? (draft.pack?.requiresChoice ? null : draft.pack?.unitsPerCase);
}

// Bulk accepts saved prefills only. A row with unsaved edits stays in the individual deck.
export function section(row: ReviewRow, demoted: boolean, draft?: Draft) {
  const { line, prefill } = row;
  if (line.status === 'Dismissed') return 'skipped';
  if (line.status === 'Confirmed' || line.status === 'Committed') return 'confirmed';
  return !demoted && !draft &&
    line.confidence === 'High' &&
    !row.requiresIndividualReview &&
    !row.breakdown &&
    prefill.productId &&
    Number(prefill.quantity) > 0 &&
    prefill.unitId &&
    prefill.locationId
    ? 'sure'
    : 'needs';
}

export function priceFor(row: ReviewRow, draft?: Draft) {
  return draft ? draft.price : row.line.price ?? row.line.suggestedPrice;
}

export function sumPrices(rows: ReviewRow[], drafts: Record<string, Draft> = {}) {
  return rows.reduce((total, row) =>
    total + Math.round(Number(priceFor(row, drafts[row.line.lineId]) ?? 0) * 100), 0) / 100;
}
