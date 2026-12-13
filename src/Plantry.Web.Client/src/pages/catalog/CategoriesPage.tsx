import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { catalogApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

const SORT_OPTIONS = [
  { value: '', label: 'Manual order' },
  { value: 'name', label: 'Name (A–Z)' },
  { value: 'name-desc', label: 'Name (Z–A)' },
  { value: 'expiry', label: 'Default expiry (soonest)' },
  { value: 'expiry-desc', label: 'Default expiry (latest)' },
];

export function CategoriesPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [sort, setSort] = useState('');
  const [name, setName] = useState('');
  const [defaultDueDays, setDefaultDueDays] = useState('');
  const [formError, setFormError] = useState<string | null>(null);
  const [draggedId, setDraggedId] = useState<string | null>(null);

  const categoriesQuery = useQuery({
    queryKey: ['catalog', 'categories', sort],
    queryFn: () => catalogApi.listCategories(sort || undefined),
  });

  const createMutation = useMutation({
    mutationFn: () =>
      catalogApi.createCategory({
        name: name.trim(),
        defaultDueDays: defaultDueDays.trim() === '' ? null : Number(defaultDueDays),
      }),
    onSuccess: () => {
      setName('');
      setDefaultDueDays('');
      setFormError(null);
      void queryClient.invalidateQueries({ queryKey: ['catalog', 'categories'] });
      showToast('Category added.');
    },
    onError: (err) => {
      setFormError(err instanceof ApiError ? err.message : 'Could not create category.');
    },
  });

  const reorderMutation = useMutation({
    mutationFn: (ids: string[]) => catalogApi.reorderCategories(ids, sort || undefined),
    onSuccess: (updated) => {
      queryClient.setQueryData(['catalog', 'categories', sort], updated);
      showToast('Category order saved.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not reorder categories.', 'error');
    },
  });

  const archiveMutation = useMutation({
    mutationFn: (id: string) => catalogApi.archiveCategory(id),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['catalog', 'categories'] });
      showToast('Category removed.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not remove category.', 'error');
    },
  });

  const categories = categoriesQuery.data?.categories ?? [];
  const isSorted = categoriesQuery.data?.isSorted ?? false;

  const moveItem = (index: number, delta: number) => {
    if (isSorted) return;
    const target = index + delta;
    if (target < 0 || target >= categories.length) return;
    const next = [...categories];
    const [item] = next.splice(index, 1);
    if (!item) return;
    next.splice(target, 0, item);
    reorderMutation.mutate(next.map((c) => c.id));
  };

  const handleDrop = (targetId: string) => {
    if (isSorted || !draggedId || draggedId === targetId) return;
    const ids = categories.map((c) => c.id);
    const fromIdx = ids.indexOf(draggedId);
    const toIdx = ids.indexOf(targetId);
    if (fromIdx === -1 || toIdx === -1) return;
    ids.splice(fromIdx, 1);
    ids.splice(toIdx, 0, draggedId);
    setDraggedId(null);
    reorderMutation.mutate(ids);
  };

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    setFormError(null);
    createMutation.mutate();
  };

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/catalog"
        backLabel="Catalog"
        title="Categories"
        subtitle="Group products across your pantry and shopping list, with optional default shelf-life."
        actions={
          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="categories-sort">
              Sort
            </label>
            <select
              id="categories-sort"
              className={uiStyles.select}
              value={sort}
              onChange={(e) => setSort(e.target.value)}
            >
              {SORT_OPTIONS.map((opt) => (
                <option key={opt.value} value={opt.value}>
                  {opt.label}
                </option>
              ))}
            </select>
          </div>
        }
      />

      {isSorted && (
        <p className={uiStyles.hint}>
          Drag reordering is disabled in sorted views. Your persisted manual order is unchanged.
        </p>
      )}

      <Card
        title="Active categories"
        badge={<Badge>{categories.length}</Badge>}
        flush
      >
        {categoriesQuery.isLoading ? (
          <div className={uiStyles.cardBody}>
            <p className={uiStyles.hint}>Loading categories…</p>
          </div>
        ) : categories.length === 0 ? (
          <div className={uiStyles.emptyState}>
            <p>No categories yet — add your first one below.</p>
          </div>
        ) : (
          <ul className={uiStyles.rowList}>
            {categories.map((cat, idx) => (
              <li
                key={cat.id}
                className={uiStyles.rowItem}
                draggable={!isSorted}
                onDragStart={() => setDraggedId(cat.id)}
                onDragOver={(e) => {
                  if (!isSorted) e.preventDefault();
                }}
                onDrop={() => handleDrop(cat.id)}
              >
                <div className={uiStyles.rowMain}>
                  <span className={uiStyles.rowPrimary}>
                    {!isSorted && (
                      <span
                        aria-hidden="true"
                        style={{ cursor: 'grab', color: 'var(--color-text-faint)' }}
                      >
                        ⋮⋮
                      </span>
                    )}
                    {cat.name}
                  </span>
                  <span className={uiStyles.rowSecondary}>
                    {cat.defaultDueDays != null
                      ? `Default expiry: ${cat.defaultDueDays} days`
                      : 'No default expiry'}
                  </span>
                </div>
                <div className={uiStyles.rowTrailing}>
                  {!isSorted && (
                    <>
                      <button
                        type="button"
                        className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                        aria-label={`Move ${cat.name} up`}
                        disabled={idx === 0 || reorderMutation.isPending}
                        onClick={() => moveItem(idx, -1)}
                      >
                        ↑
                      </button>
                      <button
                        type="button"
                        className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                        aria-label={`Move ${cat.name} down`}
                        disabled={idx === categories.length - 1 || reorderMutation.isPending}
                        onClick={() => moveItem(idx, 1)}
                      >
                        ↓
                      </button>
                    </>
                  )}
                  <button
                    type="button"
                    className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                    disabled={archiveMutation.isPending}
                    onClick={() => archiveMutation.mutate(cat.id)}
                  >
                    Remove
                  </button>
                </div>
              </li>
            ))}
          </ul>
        )}
      </Card>

      <Card title="Add category">
        <form onSubmit={handleSubmit} className={uiStyles.cardBody} style={{ padding: 0 }}>
          {formError && (
            <div className={uiStyles.errorBanner} role="alert">
              {formError}
            </div>
          )}
          <div className={uiStyles.inlineForm}>
            <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`}>
              <label className={uiStyles.label} htmlFor="cat-name">
                Name
              </label>
              <input
                id="cat-name"
                className={uiStyles.input}
                maxLength={100}
                required
                placeholder="e.g. Produce"
                value={name}
                onChange={(e) => setName(e.target.value)}
              />
            </div>
            <div className={uiStyles.field} style={{ width: 180 }}>
              <label className={uiStyles.label} htmlFor="cat-days">
                Default expiry (days)
              </label>
              <input
                id="cat-days"
                type="number"
                min={0}
                max={3650}
                className={uiStyles.input}
                placeholder="Optional"
                value={defaultDueDays}
                onChange={(e) => setDefaultDueDays(e.target.value)}
              />
            </div>
            <button
              type="submit"
              className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
              disabled={createMutation.isPending}
            >
              {createMutation.isPending ? 'Adding…' : 'Add category'}
            </button>
          </div>
        </form>
      </Card>
    </div>
  );
}
