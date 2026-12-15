import { useState } from 'react';
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { recipeApi, refreshRecipes, type Ingredient, type Schema } from '../../api/slice7';
import { Badge, Card, Sheet, uiStyles as ui } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';
import {
  ErrorMessage,
  RatingSummary,
  amount,
  ghost,
  primary,
  price,
  scaledAmount,
  secondary,
  useDebounced,
} from './RecipeShared';
import { TagLabel } from './RecipeTags';
import shared from './Recipes.module.css';
import css from './RecipeDetail.module.css';

type Detail = Schema['RecipeDetailResponse'];

function Hero({ data }: { data: Detail }) {
  return (
    <header className={css.hero}>
      {data.hasPhoto && (
        <img
          key={data.id}
          src={recipeApi.photo(data.id)}
          alt=""
          onError={(e) => {
            e.currentTarget.hidden = true;
          }}
        />
      )}
      <div className={css.caption}>
        <div className={css.actions}>
          {data.tags
            .filter((t) => t.name)
            .map((t) => (
              <Link key={t.id} to={'/recipes?scope=all&tagId=' + t.id} className={shared.tag}>
                <TagLabel name={t.name ?? ''} />
              </Link>
            ))}
        </div>
        <h1>{data.name}</h1>
        {data.source && <div>{data.source}</div>}
      </div>
    </header>
  );
}

function RecipeFacts({ data, count }: { data: Detail; count: number }) {
  const { cost, currency, missingPriceIngredients } = data;
  const prefix = cost.completeness === 1 ? '≥ ' : '';
  return (
    <section className={css.facts} aria-label="Recipe facts">
      <dl>
        <div>
          <dt>Cook time</dt>
          <dd>{data.cookTimeMinutes == null ? '—' : data.cookTimeMinutes + ' min'}</dd>
        </div>
        <div>
          <dt>Servings</dt>
          <dd>{count}</dd>
        </div>
        <div>
          <dt>Per serving</dt>
          <dd>{cost.amount == null ? 'Unavailable' : prefix + price(cost.amount, currency)}</dd>
        </div>
      </dl>
      <div className={css.total}>
        {cost.amount != null && (
          <span>
            {prefix}
            {price(Number(cost.amount) * count, currency)} total
          </span>
        )}
        {cost.completeness === 1 && <Badge tone="warning">Partial cost</Badge>}
        {missingPriceIngredients.length > 0 && (
          <details>
            <summary>Missing prices ({missingPriceIngredients.length})</summary>
            <ul>
              {missingPriceIngredients.map((p) => (
                <li key={p.productId}>{p.productName}</li>
              ))}
            </ul>
          </details>
        )}
      </div>
    </section>
  );
}

function PantrySummary({ data }: { data: Detail }) {
  const { overall, pantry } = data;
  const tracked = Number(pantry.tracked),
    stock = Number(pantry.inStock);
  return (
    <div className={css.summary} aria-live="polite">
      {tracked ? (
        <>
          <div>
            <strong>
              {stock} of {tracked}
            </strong>{' '}
            {tracked === 1 ? 'ingredient' : 'ingredients'} in stock
          </div>
          <progress max={tracked} value={stock} aria-label="Ingredients in stock" />
          <div className={css.actions}>
            {stock > 0 && <Badge tone="success">{stock} in stock</Badge>}
            {Number(overall.lowCount) > 0 && <Badge tone="warning">{overall.lowCount} low</Badge>}
            {Number(overall.missingCount) > 0 && (
              <Badge tone="danger">{overall.missingCount} missing</Badge>
            )}
          </div>
        </>
      ) : (
        <strong>No tracked ingredients</strong>
      )}
      {Number(pantry.expired) > 0 && <Badge tone="danger">{pantry.expired} expired</Badge>}
      {Number(pantry.expiringSoon) > 0 && (
        <Badge tone="warning">
          {pantry.expiringSoon} {Number(pantry.expiringSoon) === 1 ? 'ingredient' : 'ingredients'}{' '}
          expiring soon
        </Badge>
      )}
    </div>
  );
}

function IngredientLine({ item, scale }: { item: Ingredient; scale: number }) {
  const days = item.expiresWithinDays;
  const labels = ['In stock', 'Low', 'Missing', 'Untracked', 'Via substitute'];
  return (
    <div className={css.ingredient}>
      <div className={css.identity}>
        <span className={css.product}>{item.productName}</span>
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
      <span className={css.quantity}>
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

function Ingredients({
  data,
  count,
  setCount,
}: {
  data: Detail;
  count: number;
  setCount: (value: number) => void;
}) {
  const scale = count / Number(data.defaultServings);
  return (
    <section className={css.panel}>
      <div className={css.bar}>
        <h2>Ingredients</h2>
        <div className={css.adjust}>
          <button
            className={secondary}
            aria-label="Decrease servings"
            disabled={count <= 1}
            onClick={() => setCount(count - 1)}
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
            onClick={() => setCount(count + 1)}
          >
            +
          </button>
        </div>
      </div>
      {data.groups.map((group, i) => (
        <section key={i}>
          {group.heading && <h3>{group.heading}</h3>}
          {group.items.map(({ ingredient, inclusion }, j) => {
            if (ingredient) return <IngredientLine key={j} item={ingredient} scale={scale} />;
            if (!inclusion) return null;
            const serves = Number(inclusion.servings) * scale;
            const batches = serves / Number(inclusion.subDefaultServings);
            return (
              <details key={inclusion.inclusionId} className={css.inclusion}>
                <summary>
                  <span className={css.product}>{inclusion.subName}</span>
                  <span className={css.actions}>
                    {inclusion.chip && (
                      <Badge tone={inclusion.chip.tone === 2 ? 'danger' : 'warning'}>
                        {inclusion.chip.label}
                      </Badge>
                    )}
                    <span>
                      {scaledAmount(serves, scale === 1)} {serves === 1 ? 'serving' : 'servings'} ·
                      ≈ {amount(batches)} {batches === 1 ? 'batch' : 'batches'}
                    </span>
                  </span>
                  {Number(inclusion.trackedTotalCount) > 0
                    ? inclusion.trackedInStockCount +
                      ' of ' +
                      inclusion.trackedTotalCount +
                      ' in stock'
                    : 'No tracked ingredients'}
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
    </section>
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
  const { data, error, isFetching, isPlaceholderData } = useQuery({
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
  const scaling = requested !== servings || isPlaceholderData;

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
        disabled={button.state === 2 || isFetching || scaling || shop.isPending}
        onClick={() => shop.mutate({ mode, servings: count })}
      >
        {label}
      </button>
    );
  }

  return (
    <>
      <div className={css.bar}>
        <Link className={secondary} to="/recipes">
          <span aria-hidden="true">←</span> Recipes
        </Link>
        <button className={ui.btn + ' ' + ui.btnDanger} onClick={() => setConfirm(true)}>
          Archive recipe
        </button>
      </div>
      {saved?.id === id && saved.dietNudgeEligible && <Nudge id={id} />}
      {saved?.id === id &&
        saved.rippleParentIds.map((parent) => <Nudge key={parent} id={parent} ripple />)}
      <div className={css.layout}>
        <div className={css.stack}>
          <Hero data={data} />
          <RecipeFacts data={data} count={count} />
        </div>
        <div className={css.rail}>
          <section
            className={css.panel}
            aria-label="Pantry match"
            data-ready={!scaling && data.overall.fullyCookable && Number(data.pantry.tracked) > 0}
          >
            <div className={css.availability} aria-busy={scaling}>
              <PantrySummary data={data} />
              {scaling && (
                <span className={css.updating} role="status">
                  Updating pantry match…
                </span>
              )}
            </div>
            <div className={css.controls}>
              <Link className={primary} to={'cook?servings=' + count}>
                Cook
              </Link>
              <Link className={secondary} to="edit">
                Edit recipe
              </Link>
            </div>
            <div className={css.controls}>
              {add(data.missingButton, 'missing')}
              {add(data.allButton, 'all')}
            </div>
            <Link className={css.shopping} to="/shopping">
              Shopping list <span aria-hidden="true">→</span>
            </Link>
            <ErrorMessage error={shop.error} />
          </section>
          <Ingredients data={data} count={count} setCount={setServings} />
        </div>
        <div className={css.stack}>
          <section className={css.panel}>
            <h2>Your rating</h2>
            <div className={css.stars}>
              {[1, 2, 3, 4, 5].map((i) => (
                <button
                  className={css.star}
                  key={i}
                  disabled={rating.isPending}
                  aria-label={'Rate ' + i + (i === 1 ? ' star' : ' stars')}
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
          </section>
          {data.directions.length > 0 && (
            <section className={css.panel}>
              <h2>Directions</h2>
              {data.directions.map((d, i) =>
                d.kind === 1 ? (
                  <h3 key={i}>{d.text}</h3>
                ) : (
                  <p key={i} className={css.step}>
                    <strong>{d.stepNumber}</strong>
                    {d.text}
                  </p>
                ),
              )}
            </section>
          )}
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
