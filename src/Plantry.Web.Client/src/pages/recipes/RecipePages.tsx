import { useState } from 'react';
import { Link, useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { recipeApi, refreshRecipes, type Ingredient, type Schema } from '../../api/slice7';
import {
  Badge,
  Card,
  PageHeader,
  SegmentedControl,
  Sheet,
  uiStyles as ui,
} from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';
import {
  ErrorMessage,
  Options,
  RatingSummary,
  amount,
  ghost,
  primary,
  price,
  scaledAmount,
  secondary,
  useDebounced,
} from './RecipeShared';
import css from './Recipes.module.css';

export function RecipesPage() {
  const [params, setParams] = useSearchParams();
  const [layout, setLayout] = useState(() =>
    localStorage.getItem('recipeView') === 'grid' ? 'grid' : 'gallery',
  );
  const set = (field: string, value: string) => {
    const next = new URLSearchParams(params);
    if (value) next.set(field, value);
    else next.delete(field);
    setParams(next, { replace: true });
  };
  const filters = useDebounced(params.toString());
  const { data, error } = useQuery({
    queryKey: ['recipes', 'browse', filters],
    queryFn: () => recipeApi.browse(filters),
    placeholderData: keepPreviousData,
  });
  const desc = params.get('desc') !== 'false';
  const tags = new Map(data?.tags.map((t) => [t.id, t.name]));
  return (
    <>
      <PageHeader
        title="Recipes"
        subtitle={
          data && data.cookableCount + ' cookable now · ' + data.activeRecipeCount + ' recipes'
        }
        actions={
          <Link to="/recipes/new" className={primary}>
            New recipe
          </Link>
        }
      />
      <div className={css.filters}>
        <input
          type="search"
          className={ui.input}
          aria-label="Search recipes"
          placeholder="Search recipes"
          value={params.get('q') ?? ''}
          onChange={(e) => set('q', e.target.value)}
        />
        <select
          className={ui.select}
          aria-label="Filter by tag"
          value={params.get('tagId') ?? ''}
          onChange={(e) => set('tagId', e.target.value)}
        >
          <option value="">All tags</option>
          <Options options={data?.tags ?? []} />
        </select>
        <select
          className={ui.select}
          aria-label="Sort recipes"
          value={params.get('sort') ?? 'fulfillment'}
          onChange={(e) => set('sort', e.target.value)}
        >
          <option value="fulfillment">Pantry match</option>
          <option value="name">Name</option>
          <option value="cost">Cost</option>
          <option value="cooktime">Cook time</option>
          <option value="recent">Recently added</option>
          <option value="rating">Rating</option>
        </select>
        <button
          type="button"
          className={secondary}
          aria-label={desc ? 'Sort ascending' : 'Sort descending'}
          onClick={() => {
            const next = new URLSearchParams(params);
            next.set('sort', params.get('sort') ?? 'fulfillment');
            next.set('desc', String(!desc));
            setParams(next, { replace: true });
          }}
        >
          {desc ? '↓' : '↑'}
        </button>
      </div>
      <div className={css.actions}>
        <SegmentedControl
          ariaLabel="Recipe scope"
          value={params.get('scope') ?? 'plated'}
          options={[
            { value: 'plated', label: 'Plated' },
            { value: 'all', label: 'All' },
          ]}
          onChange={(v) => set('scope', v)}
        />
        <label className={ui.checkboxRow}>
          <input
            type="checkbox"
            checked={params.get('soon') === 'true'}
            onChange={(e) => set('soon', e.target.checked ? 'true' : '')}
          />
          Use soon
        </label>
        <SegmentedControl
          ariaLabel="View"
          value={layout}
          options={[
            { value: 'gallery', label: 'Gallery' },
            { value: 'grid', label: 'Grid' },
          ]}
          onChange={(v) => {
            localStorage.setItem('recipeView', v);
            setLayout(v);
          }}
        />
      </div>
      <ErrorMessage error={error} />
      {!error && !data && <p role="status">Loading recipes…</p>}
      {data && data.rows.length === 0 && (
        <Card title="No recipes to show">
          <button className={secondary} onClick={() => setParams({ scope: 'all' })}>
            Show all recipes
          </button>
        </Card>
      )}
      {data && (
        <div className={layout === 'gallery' ? css.gallery : css.grid}>
          {data.rows.map((row) => (
            <article key={row.recipeId} className={css.tile}>
              {row.hasPhoto && (
                <Link to={'/recipes/' + row.recipeId} tabIndex={-1} aria-hidden="true">
                  <img
                    className={css.photo}
                    src={recipeApi.photo(row.recipeId)}
                    alt=""
                    loading="lazy"
                  />
                </Link>
              )}
              <div className={css.tileBody}>
                <div className={css.stack}>
                  <Link className={css.title} to={'/recipes/' + row.recipeId}>
                    {row.name}
                  </Link>
                  <div className={css.actions}>
                    {row.fullyCookable && <Badge tone="success">Cook tonight</Badge>}
                    {row.hasIngredientExpiringSoon && <Badge tone="warning">Use soon</Badge>}
                    {!row.isPlated && <Badge>Component</Badge>}
                  </div>
                  <div className={css.actions}>
                    {row.tagIds.map(
                      (id) =>
                        tags.has(id) && (
                          <button key={id} className={css.tag} onClick={() => set('tagId', id)}>
                            {tags.get(id)}
                          </button>
                        ),
                    )}
                  </div>
                </div>
                <div className={css.stack}>
                  <progress
                    max="100"
                    value={Number(row.fulfillmentPct)}
                    aria-label="Pantry match"
                  />
                  <span>
                    {row.inStockCount} of {row.totalIngredientCount} in stock · {row.fulfillmentPct}
                    %
                  </span>
                  <span className={ui.hint}>
                    {row.defaultServings} servings{' '}
                    {row.cookTimeMinutes != null && ' · ' + row.cookTimeMinutes + ' min'}{' '}
                    {row.costPerServing != null &&
                      ' · ' +
                        (row.costCompleteness === 1 ? '≥ ' : '') +
                        price(row.costPerServing, data.currency) +
                        '/serving'}
                  </span>
                  {row.myStars != null && <span>My rating · {row.myStars} ★</span>}
                  <RatingSummary avg={row.householdAvg} rows={row.breakdown} />
                </div>
              </div>
            </article>
          ))}
        </div>
      )}
    </>
  );
}

function IngredientLine({ item, scale }: { item: Ingredient; scale: number }) {
  const days = item.expiresWithinDays;
  const labels = ['In stock', 'Low', 'Missing', 'Untracked', 'Via substitute'];
  return (
    <div className={ui.rowItem}>
      <div className={ui.rowMain}>
        <span className={ui.rowPrimary}>{item.productName}</span>
        <div className={css.actions}>
          {item.unitMismatch ? (
            <details>
              <summary>Unit mismatch</summary>Add a conversion in{' '}
              <Link to={'/catalog/products/' + item.productId}>Catalog</Link> to compare pantry
              stock.
            </details>
          ) : (
            <Badge
              tone={
                item.status === 2
                  ? 'danger'
                  : item.status === 1
                    ? 'warning'
                    : item.status === 3
                      ? 'neutral'
                      : 'success'
              }
            >
              {labels[item.status]}
            </Badge>
          )}
          {!!item.substituteNames?.length && (
            <span className={ui.hint}>{item.substituteNames.join(', ')}</span>
          )}
          {days != null && (
            <Badge tone={Number(days) < 0 ? 'danger' : 'warning'}>
              {Number(days) < 0
                ? 'Expired'
                : Number(days) === 0
                  ? 'Expires today'
                  : 'Expires in ' + days + 'd'}
            </Badge>
          )}
        </div>
      </div>
      <span className={ui.mono}>
        {item.quantity != null
          ? (scale === 1 && item.displayQuantity
              ? item.displayQuantity
              : scaledAmount(Number(item.quantity) * scale, item.isFractionStyle)) +
            ' ' +
            (item.unitCode ?? '')
          : 'To taste'}
      </span>
    </div>
  );
}

function Nudge({ id, ripple = false }: { id: string; ripple?: boolean }) {
  const client = useQueryClient();
  const query = useQuery({
    queryKey: ['recipe-nudge', id, ripple],
    queryFn: () => recipeApi.nudge(id, ripple),
    retry: false,
    staleTime: Infinity,
    gcTime: 0,
  });
  const respond = useMutation({
    mutationFn: (tagId: string | null) => recipeApi.resolve(id, tagId),
    onSuccess: () => void client.invalidateQueries({ queryKey: ['recipes'] }),
  });
  const n = query.data?.direct ?? query.data?.ripple;
  if (!n || respond.isSuccess) return null;
  return (
    <Card
      title={
        'Check ' + n.dietTagName + (query.data?.ripple ? ' on ' + query.data.ripple.parentName : '')
      }
    >
      <p>{n.ingredientName} may conflict with this diet tag.</p>
      <div className={css.actions}>
        <button
          className={secondary}
          disabled={respond.isPending}
          onClick={() => respond.mutate(null)}
        >
          Keep it
        </button>
        <button
          className={primary}
          disabled={respond.isPending}
          onClick={() => respond.mutate(n.dietTagId)}
        >
          Remove tag
        </button>
      </div>
      <ErrorMessage error={respond.error} />
    </Card>
  );
}

export function RecipeDetailPage() {
  const { id = '' } = useParams();
  return <RecipeDetail key={id} id={id} />;
}

function RecipeDetail({ id }: { id: string }) {
  const [servings, setServings] = useState<number>();
  const [confirm, setConfirm] = useState(false);
  const requested = useDebounced(servings);
  const { state } = useLocation();
  const saved = state?.saved as Schema['SavedRecipe'] | undefined;
  const { data, error, isFetching } = useQuery({
    queryKey: ['recipes', 'detail', id, requested],
    queryFn: () => recipeApi.detail(id, requested),
    placeholderData: keepPreviousData,
  });
  const client = useQueryClient();
  const navigate = useNavigate();
  const { showToast } = useToast();
  const refresh = () => {
    refreshRecipes(client);
    void client.invalidateQueries({ queryKey: ['recipes', 'detail', id] });
  };
  const rating = useMutation({
    mutationFn: (stars: number) => recipeApi.rate(id, stars),
    onSuccess: refresh,
  });
  const archive = useMutation({
    mutationFn: () => recipeApi.archive(id),
    onSuccess: () => {
      refreshRecipes(client);
      navigate('/recipes', { replace: true });
    },
  });
  const shop = useMutation({
    mutationFn: (body: Schema['RecipeShopRequest']) => recipeApi.shop(id, body),
    onSuccess: ({ summary }) => {
      showToast(
        summary.added +
          ' added · ' +
          summary.alreadyPresent +
          ' already on the list · ' +
          summary.checkedOff +
          ' checked off',
      );
      refresh();
    },
  });
  if (!data) return error ? <ErrorMessage error={error} /> : <p role="status">Loading recipe…</p>;
  const count = servings ?? Number(data.defaultServings);
  const scale = count / Number(data.defaultServings);
  function add(button: Schema['AddButtonView'] | null, mode: 'missing' | 'all') {
    if (!button?.show) return null;
    const label =
      button.state === 2
        ? 'Added'
        : button.state === 1
          ? 'Add ' + button.pendingLines + ' more'
          : mode === 'all'
            ? 'Add all'
            : 'Add ' + button.pendingLines + ' missing';
    return (
      <button
        className={secondary}
        disabled={button.state === 2 || isFetching || requested !== servings || shop.isPending}
        onClick={() => shop.mutate({ mode, servings: count })}
      >
        {label}
      </button>
    );
  }
  return (
    <>
      <PageHeader
        backTo="/recipes"
        backLabel="Recipes"
        title={data.name}
        subtitle={[data.cookTimeMinutes != null ? data.cookTimeMinutes + ' min' : '', data.source]
          .filter(Boolean)
          .join(' · ')}
        actions={
          <>
            <Link to="edit" className={secondary}>
              Edit recipe
            </Link>
            <Link to={'cook?servings=' + count} className={primary}>
              Cook
            </Link>
          </>
        }
      />
      {saved?.id === id && saved.dietNudgeEligible && <Nudge id={id} />}
      {saved?.id === id &&
        saved.rippleParentIds.map((parent) => <Nudge key={parent} id={parent} ripple />)}
      <div className={css.columns}>
        <div className={css.stack}>
          {data.hasPhoto && <img className={css.hero} src={recipeApi.photo(id)} alt={data.name} />}
          <div className={css.actions}>
            {data.tags.map((t) => (
              <Link key={t.id} to={'/recipes?scope=all&tagId=' + t.id} className={css.tag}>
                {t.name}
              </Link>
            ))}
          </div>
          <Card
            title="Ingredients"
            headerActions={
              <div className={css.actions}>
                <button
                  className={secondary}
                  aria-label="Decrease servings"
                  disabled={count <= 1}
                  onClick={() => setServings(count - 1)}
                >
                  −
                </button>
                <span aria-live="polite">
                  {count} {count === 1 ? 'serving' : 'servings'}
                </span>
                <button
                  className={secondary}
                  aria-label="Increase servings"
                  disabled={count >= 24}
                  onClick={() => setServings(count + 1)}
                >
                  +
                </button>
              </div>
            }
          >
            {data.groups.map((group, i) => (
              <section key={i}>
                {group.heading && <h3>{group.heading}</h3>}
                {group.items.map(({ ingredient, inclusion }, j) => {
                  if (ingredient) return <IngredientLine key={j} item={ingredient} scale={scale} />;
                  if (!inclusion) return null;
                  const serves = Number(inclusion.servings) * scale;
                  return (
                    <details key={inclusion.inclusionId} className={ui.disclosure}>
                      <summary>
                        {inclusion.subName} · {scaledAmount(serves, scale === 1)} servings · ≈{' '}
                        {amount(serves / Number(inclusion.subDefaultServings))} batch ·{' '}
                        {inclusion.trackedInStockCount}/{inclusion.trackedTotalCount} in stock{' '}
                        {inclusion.chip?.label}
                      </summary>
                      <Link to={'/recipes/' + inclusion.subRecipeId}>View {inclusion.subName}</Link>
                      {inclusion.children.map((child, k) => (
                        <IngredientLine key={k} item={child} scale={scale} />
                      ))}
                    </details>
                  );
                })}
              </section>
            ))}
          </Card>
          {data.directions.length > 0 && (
            <Card title="Directions">
              {data.directions.map((d, i) =>
                d.kind === 1 ? (
                  <h3 key={i}>{d.text}</h3>
                ) : (
                  <p key={i} className={css.step}>
                    <strong>{d.stepNumber}.</strong> {d.text}
                  </p>
                ),
              )}
            </Card>
          )}
        </div>
        <div className={css.stack}>
          <Card
            title="Pantry match"
            badge={
              <Badge tone={data.overall.fullyCookable ? 'success' : 'warning'}>
                {data.overall.fullyCookable
                  ? 'Cook tonight'
                  : data.overall.missingCount + ' missing · ' + data.overall.lowCount + ' low'}
              </Badge>
            }
          >
            <div className={css.actions}>
              {add(data.missingButton, 'missing')}
              {add(data.allButton, 'all')}
              <Link to="/shopping">Shopping list</Link>
            </div>
            <ErrorMessage error={shop.error} />
            <p>
              {price(data.cost.amount, data.currency)} per serving{' '}
              {data.cost.amount != null &&
                ' · ' + price(Number(data.cost.amount) * count, data.currency) + ' total'}
            </p>
            {!!data.missingPriceIngredients.length && (
              <details>
                <summary>Missing prices ({data.missingPriceIngredients.length})</summary>
                {data.missingPriceIngredients.map((p) => (
                  <p key={p.productId}>{p.productName}</p>
                ))}
              </details>
            )}
          </Card>
          <Card title="Your rating">
            <div className={css.actions}>
              {[1, 2, 3, 4, 5].map((i) => (
                <button
                  className={css.star}
                  key={i}
                  disabled={rating.isPending}
                  aria-label={'Rate ' + i + ' stars'}
                  aria-pressed={i === Number(data.rating.myStars)}
                  onClick={() => rating.mutate(i)}
                >
                  {i <= Number(data.rating.myStars) ? '★' : '☆'}
                </button>
              ))}
              {Number(data.rating.myStars) > 0 && (
                <button
                  disabled={rating.isPending}
                  className={ghost}
                  onClick={() => rating.mutate(0)}
                >
                  Clear rating
                </button>
              )}
            </div>
            {data.rating.showHouseholdLine && (
              <RatingSummary avg={data.rating.householdAvg} rows={data.rating.breakdown} />
            )}
            <ErrorMessage error={rating.error} />
          </Card>
          <button className={ghost} onClick={() => setConfirm(true)}>
            Archive recipe
          </button>
        </div>
      </div>
      <Sheet open={confirm} title="Archive recipe?" onClose={() => setConfirm(false)}>
        <p>{data.name} will leave your recipe collection.</p>
        <ErrorMessage error={archive.error} />
        <button
          className={ui.btn + ' ' + ui.btnDanger}
          disabled={archive.isPending}
          onClick={() => archive.mutate()}
        >
          Archive
        </button>
      </Sheet>
    </>
  );
}
