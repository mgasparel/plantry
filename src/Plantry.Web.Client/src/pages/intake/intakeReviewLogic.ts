import type { PurchaseLine, ReviewRow, StagedProduct, IntakeOptions } from '../../api/slice6';

export type Draft = PurchaseLine & {
  skuId: string | null;
  stagedProductId: string | null;
  createNew: boolean;
};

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
    unitId: product?.defaults.unitId ?? draft.unitId,
    locationId: product?.defaults.locationId ?? draft.locationId,
    expiryDate: product ? product.defaults.expiry : draft.expiryDate,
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
    unitId: product.defaultUnitId,
    locationId: product.defaultLocationId ?? draft.locationId,
  };
}

// Bulk eligibility uses only the server prefill, never unsaved changes made in the editor.
export function section(row: ReviewRow, demoted: boolean) {
  const { line, prefill } = row;
  if (line.status === 'Dismissed') return 'skipped';
  if (line.status === 'Confirmed' || line.status === 'Committed') return 'confirmed';
  return !demoted &&
    line.confidence === 'High' &&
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
