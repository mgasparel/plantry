import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { recipeApi, type Schema } from '../../api/slice7';
import { Badge, uiStyles as ui } from '../../components/ui/Primitives';
import { TagLabel } from './RecipeTags';
import { RatingSummary, price } from './RecipeShared';
import { RecipeThumbnail } from '../../components/ui/RecipeThumbnail';
import css from './Recipes.module.css';

export const sortColumns = [
  ['name', 'Name'],
  ['fulfillment', 'Pantry match'],
  ['cost', 'Cost per serving'],
  ['cooktime', 'Cook time'],
  ['rating', 'Rating'],
] as const;

interface Props {
  data: Schema['RecipeBrowseResponse'];
  grid: boolean;
  sort: string;
  descending: boolean;
  onSort: (key: string) => void;
  onTag: (id: string) => void;
}

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <td>
      <span className={css.fieldLabel}>{label}</span>
      {children}
    </td>
  );
}

export function RecipeResults({ data, grid, sort, descending, onSort, onTag }: Props) {
  const tags = new Map(data.tags.map((tag) => [tag.id, tag.name]));
  const results = data.rows.map((row) => {
    const photoUrl = row.hasPhoto ? recipeApi.photo(row.recipeId) : null;
    const title = (
      <Link className={css.title} to={'/recipes/' + row.recipeId}>
        {row.name}
      </Link>
    );
    const labels = row.tagIds.map((id) => {
      const name = tags.get(id);
      return (
        name && (
          <button type="button" className={css.tag} key={id} onClick={() => onTag(id)}>
            <TagLabel name={name} />
          </button>
        )
      );
    });
    const badges = (
      <>
        {row.fullyCookable && <Badge tone="success">Cook tonight</Badge>}
        {row.hasIngredientExpiringSoon && <Badge tone="warning">Use soon</Badge>}
        {!row.isPlated && <Badge>Component</Badge>}
      </>
    );
    const match = (
      <div className={css.match}>
        <strong>{row.fulfillmentPct}%</strong>
        <progress max="100" value={Number(row.fulfillmentPct)} aria-label="Pantry match" />
        <span className={ui.hint}>
          {row.inStockCount} of {row.totalIngredientCount} in stock
        </span>
      </div>
    );
    const cost =
      row.costPerServing != null &&
      (row.costCompleteness === 1 ? '≥ ' : '') + price(row.costPerServing, data.currency);
    const time = row.cookTimeMinutes != null && row.cookTimeMinutes + ' min';
    const rating = (
      <>
        <RatingSummary avg={row.householdAvg} rows={row.breakdown} />
        {row.myStars != null && <span className={ui.hint}>My rating · {row.myStars} ★</span>}
      </>
    );
    if (!grid) {
      return (
        <article key={row.recipeId} className={css.tile}>
          {photoUrl && (
            <img
              key={photoUrl}
              className={css.photo}
              src={photoUrl}
              alt=""
              loading="lazy"
              onError={(e) => {
                e.currentTarget.hidden = true;
              }}
            />
          )}
          <div className={css.tileTop}>
            <div className={css.labels}>{labels}</div>
            <div className={css.status}>{badges}</div>
          </div>
          <div className={css.tileBody}>
            <div className={css.ratings}>{rating}</div>
            {title}
            <div className={css.facts}>
              <strong>{row.fulfillmentPct}% match</strong>
              <span>{time || 'Time —'}</span>
              <span>{cost ? cost + '/serving' : 'Cost —'}</span>
            </div>
            <div className={css.portions}>
              <span>
                {row.inStockCount} of {row.totalIngredientCount} in stock
              </span>
              <span>
                {row.defaultServings} {Number(row.defaultServings) === 1 ? 'serving' : 'servings'}
              </span>
            </div>
          </div>
        </article>
      );
    }

    return (
      <tr key={row.recipeId}>
        <th scope="row">
          <div className={css.name}>
            <RecipeThumbnail className={css.photo} src={photoUrl} loading="lazy" />
            <div className={css.identity}>
              {title}
              <div className={css.labels}>
                {badges}
                {labels}
              </div>
            </div>
          </div>
        </th>
        <Field label="Pantry match">{match}</Field>
        <Field label="Cost per serving">{cost || '—'}</Field>
        <Field label="Cook time">{time || '—'}</Field>
        <Field label="Rating">
          {row.householdAvg == null && row.myStars == null ? '—' : rating}
        </Field>
        <Field label="Serves">{row.defaultServings}</Field>
      </tr>
    );
  });

  if (!grid) return <div className={css.gallery}>{results}</div>;
  return (
    <div className={css.comparison} role="region" aria-label="Recipe comparison" tabIndex={0}>
      <table aria-label="Recipes">
        <thead>
          <tr>
            {sortColumns.map(([key, label]) => (
              <th
                key={key}
                scope="col"
                aria-sort={key === sort ? (descending ? 'descending' : 'ascending') : undefined}
              >
                <button type="button" onClick={() => onSort(key)}>
                  {label}
                  <span aria-hidden="true">{key !== sort ? '↕' : descending ? '↓' : '↑'}</span>
                </button>
              </th>
            ))}
            <th scope="col">Serves</th>
          </tr>
        </thead>
        <tbody>{results}</tbody>
      </table>
    </div>
  );
}
