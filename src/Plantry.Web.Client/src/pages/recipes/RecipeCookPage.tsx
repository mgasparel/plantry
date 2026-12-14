import { Fragment, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { recipeApi, refreshRecipes, type CookLine, type Schema } from '../../api/slice7';
import { useToast } from '../../components/ui/ToastContext';
import { ErrorMessage, Options } from './RecipeShared';
import { CookCard, CookProductSearch, Icon, smallButton, Stepper } from './CookControls';
import { CookIngredient, type LineEdit } from './CookIngredient';
import css from './RecipeCook.module.css';

type Edits = Record<string, LineEdit>;
type Product = Schema['CatalogSearchProductDto'];
type Extra = { product: Product; quantity: string; unitId: string };

export function skipped(path: string, paths: string[]) {
  return paths.some((p) => path === p || path.startsWith(p + '/'));
}

function servings(n: number | string) {
  return Number(Number(n).toFixed(3)) + ' serving' + (Number(n) === 1 ? '' : 's');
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
  const lines = [...cook.lines, ...cook.inclusionGroups.flatMap((g) => g.lines)];
  const { changes, count } = cookChanges(lines, edits, paths);
  const hasShortfall = lines.some((line) => line.isShortfall);
  const hasGap = lines.some((line) => line.isUnitGap);
  const skippedCount = Object.values(edits).filter((edit) => edit.skip).length;
  const backTo = '/recipes/' + cook.recipeId;
  const confirm = useMutation({
    mutationFn: () =>
      recipeApi.confirm(cook.recipeId, {
        ...changes,
        servings: cook.desiredServings,
        plannedDishId,
        eatingTonight: params.has('eatingTonight') ? Number(params.get('eatingTonight')) : null,
        pickedYieldProductId: Number(store) > 0 ? picked?.id : undefined,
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
      if (plannedDishId)
        navigate(
          '/meal-plan' +
            (params.has('week') ? '?week=' + encodeURIComponent(params.get('week')!) : ''),
        );
      else navigate('/recipes/' + cook.recipeId);
    },
  });

  function renderLines(rows: CookLine[], label: string, groupSkipped = false) {
    return (
      <div role="list" className={css.ingList} aria-label={label}>
        {rows.map((line, i) => {
          const key = line.lineKey;
          const edit = edits[key] ?? {};
          return (
            <Fragment key={key}>
              {line.groupHeading && line.groupHeading !== rows[i - 1]?.groupHeading && (
                <div className={css.ingGroupHeading}>{line.groupHeading}</div>
              )}
              <CookIngredient
                line={line}
                edit={edit}
                groupSkipped={groupSkipped}
                update={(patch) => setEdits({ ...edits, [key]: { ...edit, ...patch } })}
              />
            </Fragment>
          );
        })}
        {!lines.length && !cook.inclusionGroups.length && (
          <p className={css.empty}>No tracked ingredients.</p>
        )}
      </div>
    );
  }

  return (
    <form
      className={css.page}
      onSubmit={(e) => {
        e.preventDefault();
        if (!confirm.isPending) confirm.mutate();
      }}
    >
      <Link to={backTo} className={css.back}>
        <Icon name="chevron" /> Back to recipe
      </Link>
      <div className={css.grid}>
        <div>
          <header className={css.header}>
            <h1 className={css.title}>
              <Icon name="flame" />
              Cook {cook.recipeName}
            </h1>
            <p className={css.sub}>
              {servings(cook.desiredServings)}
              {Number(cook.scale) !== 1 && (
                <span className={css.scaleBadge}>×{Number(Number(cook.scale).toPrecision(3))}</span>
              )}
            </p>
          </header>
          {hasShortfall && (
            <div role="alert" className={css.shortfallNotice}>
              <Icon name="alert" />
              <span>
                <b>Some ingredients are running low or missing.</b> You can still confirm — the cook
                will use whatever is available.
              </span>
            </div>
          )}
          {hasGap && (
            <div role="status" className={css.unitgapNotice}>
              <Icon name="info" />
              <span>
                <b>Some ingredients need a unit conversion.</b> You can still confirm — they'll be
                deducted automatically once the conversion is known.
              </span>
            </div>
          )}
          <CookCard
            title="Ingredients"
            subtitle={
              <>
                Scaled to {servings(cook.desiredServings)}
                {Number(cook.desiredServings) !== Number(cook.defaultServings) &&
                  ' from ' + cook.defaultServings + ' default'}
              </>
            }
          >
            {renderLines(cook.lines, 'Ingredients')}
          </CookCard>
          {cook.inclusionGroups.map((g) => {
            const path = g.pathKey;
            const own = paths.includes(path);
            const ancestor = skipped(
              path,
              paths.filter((p) => p !== path),
            );
            const inactive = own || ancestor;
            return (
              <CookCard
                key={path}
                title={g.subRecipeName}
                subtitle={servings(g.effectiveServings)}
                className={css.inclusionGroup + (inactive ? ' ' + css.inclusionGroupSkipped : '')}
                action={
                  <button
                    type="button"
                    className={smallButton + ' ' + css.inclusionSkipBtn}
                    aria-pressed={inactive}
                    disabled={ancestor}
                    onClick={() =>
                      setPaths(own ? paths.filter((p) => p !== path) : [...paths, path])
                    }
                  >
                    {inactive ? 'Undo' : 'Skip all'}
                  </button>
                }
              >
                {renderLines(g.lines, g.subRecipeName + ' ingredients', inactive)}
              </CookCard>
            );
          })}
          <CookCard
            title="Add a product"
            className={css.add + ' ' + css.cardOverflowVisible}
            subtitle="Add an existing product to just this cook — it's consumed with the recipe but doesn't change the recipe itself."
          >
            <div className={css.cardBody}>
              <div className={css.addSearch}>
                <CookProductSearch
                  onPick={(product) =>
                    setExtra([...extra, { product, unitId: product.defaultUnitId, quantity: '1' }])
                  }
                />
              </div>
              {extra.map((item, i) => {
                const update = (patch: Partial<Extra>) =>
                  setExtra(extra.map((a, j) => (i === j ? { ...a, ...patch } : a)));
                return (
                  <div className={css.addedRow} key={i}>
                    <div className={css.addedRowBody}>
                      <span className={css.addedRowName}>{item.product.name}</span>
                      <span className={css.addedRowBadge}>added</span>
                    </div>
                    <div className={css.addedRowQty}>
                      <Stepper
                        label="Added product quantity"
                        value={item.quantity}
                        min={0.0001}
                        onChange={(quantity) => update({ quantity })}
                      />
                      <select
                        aria-label="Added product unit"
                        required
                        className={css.fieldInput + ' ' + css.addedRowUnitSel}
                        value={item.unitId}
                        onChange={(e) => update({ unitId: e.target.value })}
                      >
                        <Options options={units} />
                      </select>
                    </div>
                    <button
                      type="button"
                      className={smallButton + ' ' + css.addedRowRemove}
                      onClick={() => setExtra(extra.filter((_, j) => i !== j))}
                    >
                      Remove
                    </button>
                  </div>
                );
              })}
            </div>
          </CookCard>
        </div>
        <aside className={css.rail}>
          <CookCard
            title="Ready to cook?"
            className={css.cardOverflowVisible}
            subtitle={
              hasShortfall ? (
                <span className={css.warn}>
                  Some ingredients are short — you can still proceed.
                </span>
              ) : hasGap ? (
                <span className={css.info}>
                  Some ingredients need a conversion — you can still proceed.
                </span>
              ) : (
                <span className={css.ok}>Everything looks good.</span>
              )
            }
          >
            <div className={css.cardBody}>
              <div className={css.railSummary} role="status" aria-label="Recipe totals">
                <div className={css.railStat}>
                  <span className={css.railStatVal}>{count}</span>
                  <span className={css.railStatLbl}>ingredients</span>
                </div>
                {skippedCount > 0 && (
                  <div className={css.railStat}>
                    <span className={css.railStatVal}>{skippedCount}</span>
                    <span className={css.railStatLbl}>skipped</span>
                  </div>
                )}
              </div>
              <Leftovers
                fromPlan={!!plannedDishId}
                output={cook.yield}
                store={store}
                setStore={setStore}
                picked={picked}
                setPicked={setPicked}
                expiry={expiry}
                setExpiry={setExpiry}
              />
              <div className={css.actions}>
                <ErrorMessage error={confirm.error} />
                <button className={css.btn + ' ' + css.btnCook} disabled={confirm.isPending}>
                  <Icon name="flame" /> Confirm cook
                </button>
                <Link to={backTo} className={css.btn + ' ' + css.btnSecondary}>
                  Cancel
                </Link>
              </div>
            </div>
          </CookCard>
        </aside>
      </div>
    </form>
  );
}

function Leftovers({
  fromPlan,
  output,
  store,
  setStore,
  picked,
  setPicked,
  expiry,
  setExpiry,
}: {
  fromPlan: boolean;
  output: Schema['CookYieldView'];
  store: string;
  setStore: (value: string) => void;
  picked: Product | null;
  setPicked: (product: Product | null) => void;
  expiry: string;
  setExpiry: (date: string) => void;
}) {
  const [searching, setSearching] = useState(false);
  const [days, setDays] = useState<number | null>(null);
  function pickExpiry(n: number) {
    const date = new Date();
    date.setDate(date.getDate() + n);
    const pad = (v: number) => String(v).padStart(2, '0');
    setExpiry(date.getFullYear() + '-' + pad(date.getMonth() + 1) + '-' + pad(date.getDate()));
    setDays(n);
  }
  return (
    <div className={css.leftovers}>
      {fromPlan && (
        <span className={css.badge + ' ' + css.badgeInfo}>
          <Icon name="clock" />
          From your plan
        </span>
      )}
      <label className={css.fieldLabel} htmlFor="store">
        Storing leftovers of <strong>{output.productName}</strong>?
      </label>
      <div className={css.formGridUnitSuffix}>
        <input
          id="store"
          type="number"
          min="0"
          step="any"
          className={css.fieldInput}
          value={store}
          onChange={(e) => setStore(e.target.value)}
        />
        <span className={css.formGridUnitSuffixLabel}>
          {picked?.defaultUnitCode ?? output.unitCode}
        </span>
      </div>
      {output.prefillHint && (
        <div className={css.yieldHint}>
          <b>{output.prefillHint}</b> — adjust freely.
        </div>
      )}
      {Number(store) > 0 && (
        <>
          <div className={css.expiry}>
            <label className={css.fieldLabel} htmlFor="expiry">
              Use by (optional)
            </label>
            <div className={css.filterChipBar}>
              {[2, 3, 5, 7].map((n) => (
                <button
                  key={n}
                  className={css.filterChip}
                  type="button"
                  aria-pressed={n === days}
                  onClick={() => pickExpiry(n)}
                >
                  {n === 7 ? '1 week' : n + ' days'}
                </button>
              ))}
            </div>
            <input
              id="expiry"
              className={css.fieldInput}
              type="date"
              value={expiry}
              onChange={(e) => {
                setDays(null);
                setExpiry(e.target.value);
              }}
            />
          </div>
          {!output.hasDeclaredYield &&
            (picked ? (
              <div className={css.picked}>
                Storing under <strong>{picked.name}</strong>.{' '}
                <button type="button" className={smallButton} onClick={() => setPicked(null)}>
                  Change
                </button>
              </div>
            ) : (
              <>
                <div className={css.yieldCreate}>
                  <p className={css.cycLead}>
                    Leftovers need a pantry item to live under. Create one?
                  </p>
                  <div className={css.cycChoice}>
                    <Icon name="plus" />
                    <span>
                      {output.productName} (leftovers)
                      <small>
                        New pantry item · tracked in servings · saved on the recipe for next time
                      </small>
                    </span>
                  </div>
                  <p className={css.cycAlt}>
                    or{' '}
                    <button
                      type="button"
                      aria-expanded={searching}
                      onClick={() => setSearching(true)}
                    >
                      pick an existing pantry item…
                    </button>
                  </p>
                </div>
                {searching && (
                  <CookProductSearch
                    leftovers
                    onPick={(product) => {
                      setPicked(product);
                      setSearching(false);
                    }}
                  />
                )}
              </>
            ))}
        </>
      )}
      <p className={css.explanation}>
        {Number(store) > 0
          ? 'Adds ' + (picked?.name ?? output.productName) + ' to your pantry when you confirm.'
          : 'Eaten-now servings need no action — nothing is added to your pantry.'}
      </p>
    </div>
  );
}
