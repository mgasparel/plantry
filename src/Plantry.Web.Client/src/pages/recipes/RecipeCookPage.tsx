import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { recipeApi, refreshRecipes, type CookLine, type Schema } from '../../api/slice7';
import { Badge, Card, PageHeader, uiStyles as ui } from '../../components/ui/Primitives';
import { SearchableProductPicker } from '../../components/ui/SearchableProductPicker';
import { useToast } from '../../components/ui/ToastContext';
import { ErrorMessage, Options, amount, ghost, primary, secondary } from './RecipeShared';
import css from './Recipes.module.css';

type LineEdit = { skip?: boolean; quantity?: string; selection?: string };
type Edits = Record<string, LineEdit>;
type Product = Schema['CatalogSearchProductDto'];
type Extra = { product: Product; quantity: string; unitId: string };

export function skipped(path: string, paths: string[]) {
  return paths.some((p) => path === p || path.startsWith(p + '/'));
}

export function useUpZone(stock: number, quantity: number) {
  const left = stock - quantity;
  return left > 1e-9 && left <= stock * 0.1 + 1e-9;
}

// A repeated subrecipe can share an ingredient ID across several independent paths.
export function cookChanges(lines: CookLine[], edits: Edits, paths: string[]) {
  const skippedIngredientIds: string[] = [],
    skippedInclusionLineKeys: string[] = [];
  const pickerSelections: Schema['PickerSelectionInput'][] = [];
  const inclusionPickerSelections: Record<string, string> = {};
  const quantityOverrides: Record<string, number> = {},
    inclusionQuantityOverrides: Record<string, number> = {};
  let count = 0;
  for (const line of lines) {
    const { lineKey, ingredientId, isInclusion } = line;
    if (line.isUntracked || skipped(line.pathKey, paths)) continue;
    const edit = edits[lineKey];
    if (edit?.skip) {
      if (isInclusion) skippedInclusionLineKeys.push(lineKey);
      else skippedIngredientIds.push(ingredientId);
      continue;
    }
    count++;
    const selected =
      edit?.selection ?? line.variantOptions.find((v) => v.isAutoSelected)?.variantId;
    if (selected) {
      if (isInclusion) inclusionPickerSelections[lineKey] = selected;
      else pickerSelections.push({ ingredientId, variantId: selected });
    }
    if (edit?.quantity != null && Number(edit.quantity) !== Number(line.scaledQuantity)) {
      if (isInclusion) inclusionQuantityOverrides[lineKey] = Number(edit.quantity);
      else quantityOverrides[ingredientId] = Number(edit.quantity);
    }
  }
  return {
    count,
    changes: {
      skippedIngredientIds,
      skippedInclusionLineKeys,
      skippedInclusions: paths,
      pickerSelections,
      inclusionPickerSelections,
      quantityOverrides,
      inclusionQuantityOverrides,
    },
  };
}

export function RecipeCookPage() {
  const { id = '' } = useParams();
  const [params] = useSearchParams();
  const query = params.toString();
  const { data, error } = useQuery({
    queryKey: ['recipes', 'cook', id, query],
    queryFn: () => recipeApi.cook(id, query),
    gcTime: 0,
  });
  if (!data) return error ? <ErrorMessage error={error} /> : <p role="status">Checking pantry…</p>;
  return <CookForm key={id + query} response={data} params={params} />;
}

function CookForm({
  response: { cook, units },
  params,
}: {
  response: Schema['RecipeCookResponse'];
  params: URLSearchParams;
}) {
  const client = useQueryClient(),
    navigate = useNavigate();
  const { showToast } = useToast();
  const [edits, setEdits] = useState<Edits>({});
  const [paths, setPaths] = useState<string[]>([]);
  const [extra, setExtra] = useState<Extra[]>([]);
  const [store, setStore] = useState(String(cook.yield.suggestedQuantity));
  const [expiry, setExpiry] = useState('');
  const [picked, setPicked] = useState<Product | null>(null);
  const plannedDishId = params.get('plannedDishId');
  const { changes, count } = cookChanges(
    [...cook.lines, ...cook.inclusionGroups.flatMap((g) => g.lines)],
    edits,
    paths,
  );
  const confirm = useMutation({
    mutationFn: () =>
      recipeApi.confirm(cook.recipeId, {
        ...changes,
        servings: cook.desiredServings,
        plannedDishId,
        eatingTonight: params.has('eatingTonight') ? Number(params.get('eatingTonight')) : null,
        pickedYieldProductId: picked?.id,
        storeYieldQuantity: Number(store),
        storeYieldExpiry: Number(store) > 0 ? expiry || null : null,
        addedLines: extra.map(({ product, quantity, unitId }) => ({
          productId: product.id,
          quantity: Number(quantity),
          unitId,
        })),
      }),
    onSuccess: () => {
      refreshRecipes(client);
      showToast('Cooked ' + cook.recipeName);
      if (plannedDishId) navigate('/meal-plan' + (params.has('week') ? '?week=' + encodeURIComponent(params.get('week')!) : ''));
      else navigate('/recipes/' + cook.recipeId);
    },
  });
  function renderLines(lines: CookLine[]) {
    return lines.map((line, i) => {
      const key = line.lineKey;
      const edit = edits[key] ?? {};
      return (
        <div key={key}>
          {line.groupHeading && line.groupHeading !== lines[i - 1]?.groupHeading && (
            <h3>{line.groupHeading}</h3>
          )}
          <CookRow
            line={line}
            edit={edit}
            update={(patch) => setEdits({ ...edits, [key]: { ...edit, ...patch } })}
          />
        </div>
      );
    });
  }
  return (
    <form
      className={css.stack}
      onSubmit={(e) => {
        e.preventDefault();
        confirm.mutate();
      }}
    >
      <PageHeader
        title={'Cook ' + cook.recipeName}
        subtitle={cook.desiredServings + ' servings'}
        backTo={'/recipes/' + cook.recipeId}
        backLabel="Recipe"
      />
      <div className={css.columns}>
        <div className={css.stack}>
          {cook.lines.length > 0 && <Card title="Ingredients">{renderLines(cook.lines)}</Card>}
          {cook.inclusionGroups.map((g) => {
            const path = g.pathKey;
            const own = paths.includes(path);
            const ancestor = skipped(
              path,
              paths.filter((p) => p !== path),
            );
            return (
              <Card
                key={path}
                title={g.subRecipeName + ' · ' + amount(Number(g.effectiveServings)) + ' servings'}
                headerActions={
                  <button
                    type="button"
                    className={ghost}
                    disabled={ancestor}
                    onClick={() =>
                      setPaths(own ? paths.filter((p) => p !== path) : [...paths, path])
                    }
                  >
                    {own ? 'Undo skip' : 'Skip group'}
                  </button>
                }
              >
                {own || ancestor ? <Badge>Skipped</Badge> : renderLines(g.lines)}
              </Card>
            );
          })}
          <Card title="Other ingredients">
            {extra.map((item, i) => {
              const update = (patch: Partial<Extra>) =>
                setExtra(extra.map((a, j) => (i === j ? { ...a, ...patch } : a)));
              return (
                <div key={i} className={css.row}>
                  <strong>{item.product.name}</strong>
                  <div className={css.fields}>
                    <label>
                      Quantity
                      <input
                        required
                        className={ui.input}
                        type="number"
                        step="any"
                        min="0.0001"
                        value={item.quantity}
                        onChange={(e) => update({ quantity: e.target.value })}
                      />
                    </label>
                    <label>
                      Unit
                      <select
                        className={ui.select}
                        required
                        value={item.unitId}
                        onChange={(e) => update({ unitId: e.target.value })}
                      >
                        <Options options={units} />
                      </select>
                    </label>
                    <button
                      type="button"
                      className={ghost}
                      onClick={() => setExtra(extra.filter((_, j) => i !== j))}
                    >
                      Remove
                    </button>
                  </div>
                </div>
              );
            })}
            <SearchableProductPicker
              key={extra.length}
              id="cook-extra"
              label="Add product for this cook"
              stockableOnly
              selectedId=""
              selectedName=""
              onSelect={(product) =>
                product &&
                setExtra([...extra, { product, unitId: product.defaultUnitId, quantity: '1' }])
              }
            />
          </Card>
        </div>
        <aside className={css.stack}>
          <Card title="Store leftovers">
            <div className={css.stack}>
              <strong>
                {picked?.name ??
                  (cook.yield.hasDeclaredYield
                    ? cook.yield.productName
                    : cook.yield.productName + ' (leftovers)')}
              </strong>
              {cook.yield.prefillHint && <span>{cook.yield.prefillHint}</span>}
              <label>
                Quantity to store ({picked?.defaultUnitCode ?? cook.yield.unitCode})
                <input
                  className={ui.input}
                  type="number"
                  step="any"
                  min="0"
                  value={store}
                  onChange={(e) => setStore(e.target.value)}
                />
              </label>
              {Number(store) > 0 && (
                <>
                  {!cook.yield.hasDeclaredYield && !picked && (
                    <span>A new pantry product will be created for these leftovers.</span>
                  )}
                  {!cook.yield.hasDeclaredYield && (
                    <SearchableProductPicker
                      id="yield"
                      label="Use an existing product instead"
                      stockableOnly
                      selectedId={picked?.id ?? ''}
                      selectedName={picked?.name ?? ''}
                      onSelect={setPicked}
                    />
                  )}
                  <label>
                    Expiry date
                    <input
                      type="date"
                      className={ui.input}
                      value={expiry}
                      onChange={(e) => setExpiry(e.target.value)}
                    />
                  </label>
                </>
              )}
            </div>
          </Card>
          <div className={css.sticky}>
            <ErrorMessage error={confirm.error} />
            <span>{count + extra.length} tracked ingredients</span>
            <button className={primary} disabled={confirm.isPending}>
              Confirm cook
            </button>
          </div>
        </aside>
      </div>
    </form>
  );
}

function CookRow({
  line,
  edit,
  update,
}: {
  line: CookLine;
  edit: LineEdit;
  update: (edit: LineEdit) => void;
}) {
  const selection =
    edit.selection ?? line.variantOptions.find((v) => v.isAutoSelected)?.variantId ?? '';
  const sub = line.substitutes?.find((s) => s.productId === selection);
  const stock = Number(line.availableQuantity);
  const limit = line.isUseUpEligible && !sub ? stock : undefined;
  const qty = edit.quantity ?? String(line.scaledQuantity ?? '');
  return (
    <div className={css.row}>
      <div className={css.actions}>
        <strong>{line.productName}</strong>
        {line.isUntracked ? (
          <Badge>Untracked</Badge>
        ) : (
          <button type="button" className={ghost} onClick={() => update({ skip: !edit.skip })}>
            {edit.skip ? 'Undo skip' : 'Skip'}
          </button>
        )}
        {edit.quantity == null && line.displayQuantity && (
          <span>
            {line.displayQuantity} {line.displayUnitCode}
          </span>
        )}
        {!edit.skip && !sub && line.isShortfall && <Badge tone="warning">Shortfall</Badge>}
        {!edit.skip && line.isUnitGap && (
          <>
            <Badge tone="warning">Missing conversion</Badge>
            <Link to={'/catalog/products/' + line.productId}>Add conversion</Link>
          </>
        )}
        {!edit.skip && line.isUnitGap && line.stockQuantity != null && (
          <span>
            {amount(Number(line.stockQuantity))} {line.stockUnitCode} available
          </span>
        )}
        {!edit.skip && !line.isUnitGap && line.availableQuantity != null && (
          <span>
            {amount(stock)} {line.unitCode} available
          </span>
        )}
      </div>
      {!edit.skip && !line.isUntracked && (
        <>
          {(line.isParent || !!line.substitutes?.length) && (
            <label>
              Use for {line.productName}
              <select
                className={ui.select}
                value={selection}
                onChange={(e) =>
                  update({
                    selection: e.target.value,
                    quantity:
                      line.isUseUpEligible &&
                      Number(qty) > stock &&
                      !line.substitutes?.some((s) => s.productId === e.target.value)
                        ? String(stock)
                        : edit.quantity,
                  })
                }
              >
                {!line.variantOptions.some((v) => v.isAutoSelected) && (
                  <option value="">{line.productName}</option>
                )}
                {line.variantOptions.map((v) => (
                  <option key={v.variantId} value={v.variantId} disabled={!v.isCompatible}>
                    {v.variantName} · {v.availableQuantity} {v.unitCode}
                    {!v.isCompatible ? ' (incompatible)' : ''}
                  </option>
                ))}
                {line.substitutes?.map((s) => (
                  <option key={s.productId} value={s.productId}>
                    Substitute {s.productName} · {s.availableQuantity} {s.unitCode}
                  </option>
                ))}
              </select>
            </label>
          )}
          <div className={css.actions}>
            {line.scaledQuantity != null && (
              <label>
                Use ({line.unitCode})
                <input
                  aria-label={'Use ' + line.productName}
                  type="number"
                  required
                  className={ui.input}
                  min="0"
                  step="any"
                  max={limit}
                  value={qty}
                  onChange={(e) =>
                    update({
                      quantity:
                        limit != null && Number(e.target.value) > limit
                          ? String(limit)
                          : e.target.value,
                    })
                  }
                />
              </label>
            )}
            {sub && (
              <span>
                Recipe amount uses {sub.deductQuantity} {sub.unitCode} of {sub.productName}
              </span>
            )}
            {limit != null && useUpZone(limit, Number(qty)) && (
              <button
                type="button"
                className={secondary}
                onClick={() => update({ quantity: String(limit) })}
              >
                Use it up
              </button>
            )}
            {limit != null && limit > Number(line.scaledQuantity) && Number(qty) >= limit && (
              <button
                type="button"
                className={ghost}
                onClick={() => update({ quantity: undefined })}
              >
                Using all {amount(limit)} · Undo
              </button>
            )}
          </div>
        </>
      )}
    </div>
  );
}
