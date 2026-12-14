import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { recipeApi } from '../../api/slice7';
import { Card, PageHeader, SegmentedControl, uiStyles as ui } from '../../components/ui/Primitives';
import { ErrorMessage, Options, primary, secondary, useDebounced } from './RecipeShared';
import { TagFilters } from './RecipeTags';
import { RecipeResults, sortColumns } from './RecipeResults';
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
  const tagId = params.get('tagId') ?? '';
  const selectTag = (id: string) => set('tagId', id);
  const scope = params.get('scope')?.toLowerCase() === 'all' ? 'all' : 'plated';
  const soon = params.get('soon')?.toLowerCase() === 'true';
  const search = params.toString();
  const filters = useDebounced(search);
  const { data, error, isPlaceholderData } = useQuery({
    queryKey: ['recipes', 'browse', filters],
    queryFn: () => recipeApi.browse(filters),
    placeholderData: keepPreviousData,
  });
  // Empty-state actions must describe the current controls, even during a debounced search.
  const updating = filters !== search || isPlaceholderData;
  function clearFilters() {
    const next = new URLSearchParams(params);
    for (const field of ['q', 'tagId', 'soon']) next.delete(field);
    setParams(next, { replace: true });
  }
  const requested = params.get('sort')?.toLowerCase() ?? 'fulfillment';
  const sort =
    requested === 'recent' || sortColumns.some(([key]) => key === requested)
      ? requested
      : 'fulfillment';
  const desc = !params.has('sort') || params.get('desc')?.toLowerCase() !== 'false';
  function changeSort(key: string) {
    const next = new URLSearchParams(params);
    const descending = key === sort ? !desc : ['fulfillment', 'rating', 'recent'].includes(key);
    next.set('sort', key);
    next.set('desc', String(descending));
    setParams(next, { replace: true });
  }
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
          className={ui.select + ' ' + css.tagSelect}
          aria-label="Filter by tag"
          value={tagId}
          onChange={(e) => selectTag(e.target.value)}
        >
          <option value="">All tags</option>
          <Options options={data?.tags ?? []} />
        </select>
        <select
          className={ui.select}
          aria-label="Sort recipes"
          value={sort}
          onChange={(e) => changeSort(e.target.value)}
        >
          {sortColumns.map(([key, label]) => (
            <option key={key} value={key}>
              {label}
            </option>
          ))}
          <option value="recent">Recently added</option>
        </select>
        <button
          type="button"
          className={secondary}
          aria-label={desc ? 'Sort ascending' : 'Sort descending'}
          onClick={() => changeSort(sort)}
        >
          {desc ? '↓' : '↑'}
        </button>
      </div>
      <div className={css.actions}>
        <SegmentedControl
          ariaLabel="Recipe scope"
          value={scope}
          options={[
            { value: 'plated', label: 'Plated' },
            { value: 'all', label: 'All' },
          ]}
          onChange={(v) => set('scope', v)}
        />
        <label className={ui.checkboxRow}>
          <input
            type="checkbox"
            checked={soon}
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
      <TagFilters tags={data?.tags ?? []} selected={tagId} onChange={selectTag} />
      <ErrorMessage error={error} />
      {!error && (!data || (updating && !data.rows.length)) && (
        <p role="status">Loading recipes…</p>
      )}
      {!error && !updating && data && data.rows.length === 0 && (
        <EmptyRecipes
          emptyLibrary={Number(data.activeRecipeCount) === 0}
          plated={scope === 'plated'}
          filtered={Boolean(params.get('q')?.trim() || params.get('tagId') || soon)}
          showAll={() => set('scope', 'all')}
          clearFilters={clearFilters}
        />
      )}
      {data && data.rows.length > 0 && (
        <RecipeResults
          data={data}
          grid={layout === 'grid'}
          sort={sort}
          descending={desc}
          onSort={changeSort}
          onTag={selectTag}
        />
      )}
    </>
  );
}

function EmptyRecipes({
  emptyLibrary,
  plated,
  filtered,
  showAll,
  clearFilters,
}: {
  emptyLibrary: boolean;
  plated: boolean;
  filtered: boolean;
  showAll: () => void;
  clearFilters: () => void;
}) {
  if (emptyLibrary) {
    return (
      <Card title="No recipes yet">
        <Link className={primary} to="/recipes/new">
          Create your first recipe
        </Link>
      </Card>
    );
  }
  if (plated) {
    return (
      <Card
        title={filtered ? 'No plated recipes match your filters' : 'No plated recipes yet'}
        subtitle={
          filtered
            ? 'Search the rest of your recipes with the same filters.'
            : 'Mark a recipe as Plated in the editor to see it here.'
        }
      >
        <button type="button" className={secondary} onClick={showAll}>
          Show all recipes
        </button>
      </Card>
    );
  }
  return (
    <Card title="No recipes match your filters">
      <button type="button" className={secondary} onClick={clearFilters}>
        Clear filters
      </button>
    </Card>
  );
}
