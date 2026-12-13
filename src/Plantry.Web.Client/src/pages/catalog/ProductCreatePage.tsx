import { useState, type FormEvent } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useMutation, useQuery } from '@tanstack/react-query';
import { catalogApi, type CatalogUnitDto } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

const DIMENSIONS = ['Mass', 'Volume', 'Count'] as const;

export function UnitOptGroups({ units }: { units: ReadonlyArray<CatalogUnitDto> }) {
  return (
    <>
      {DIMENSIONS.map((dim) => {
        const group = units.filter((u) => u.dimension === dim);
        if (group.length === 0) return null;
        return (
          <optgroup key={dim} label={dim}>
            {group.map((u) => (
              <option key={u.id} value={u.id}>
                {u.code} — {u.name}
              </option>
            ))}
          </optgroup>
        );
      })}
    </>
  );
}

export function ProductCreatePage() {
  const navigate = useNavigate();
  const { showToast } = useToast();

  const [name, setName] = useState('');
  const [defaultUnitId, setDefaultUnitId] = useState('');
  const [categoryId, setCategoryId] = useState('');
  const [defaultLocationId, setDefaultLocationId] = useState('');
  const [trackStock, setTrackStock] = useState(true);
  const [formError, setFormError] = useState<string | null>(null);

  const metaQuery = useQuery({
    queryKey: ['catalog', 'product-meta'],
    queryFn: () => catalogApi.getProductMeta(),
  });

  const createMutation = useMutation({
    mutationFn: () =>
      catalogApi.createProduct({
        name: name.trim(),
        defaultUnitId,
        categoryId: categoryId || null,
        defaultLocationId: defaultLocationId || null,
        trackStock,
      }),
    onSuccess: (created) => {
      showToast('Product created.');
      navigate(`/catalog/products/${created.id}`);
    },
    onError: (err) => {
      setFormError(err instanceof ApiError ? err.message : 'Could not create product.');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    setFormError(null);
    createMutation.mutate();
  };

  const meta = metaQuery.data;

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/catalog"
        backLabel="Catalog"
        title="New product"
        subtitle="Add a product definition to your household catalog."
      />

      <Card>
        {metaQuery.isLoading ? (
          <p className={uiStyles.hint}>Loading catalog options…</p>
        ) : (
          <form onSubmit={handleSubmit} className={uiStyles.cardBody} style={{ padding: 0 }}>
            {formError && (
              <div className={uiStyles.errorBanner} role="alert">
                {formError}
              </div>
            )}

            <div className={uiStyles.formGrid}>
              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="prod-name">
                  Name
                </label>
                <input
                  id="prod-name"
                  className={uiStyles.input}
                  maxLength={200}
                  required
                  placeholder="e.g. Whole Milk"
                  value={name}
                  onChange={(e) => setName(e.target.value)}
                />
              </div>

              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="prod-unit">
                  Default unit
                </label>
                <select
                  id="prod-unit"
                  className={uiStyles.select}
                  required
                  value={defaultUnitId}
                  onChange={(e) => setDefaultUnitId(e.target.value)}
                >
                  <option value="">Select a unit…</option>
                  {meta && <UnitOptGroups units={meta.units} />}
                </select>
              </div>

              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="prod-cat">
                  Category
                </label>
                <select
                  id="prod-cat"
                  className={uiStyles.select}
                  value={categoryId}
                  onChange={(e) => setCategoryId(e.target.value)}
                >
                  <option value="">None</option>
                  {meta?.categories.map((c) => (
                    <option key={c.id} value={c.id}>
                      {c.name}
                    </option>
                  ))}
                </select>
              </div>

              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="prod-loc">
                  Default location
                </label>
                <select
                  id="prod-loc"
                  className={uiStyles.select}
                  value={defaultLocationId}
                  onChange={(e) => setDefaultLocationId(e.target.value)}
                >
                  <option value="">None</option>
                  {meta?.locations.map((l) => (
                    <option key={l.id} value={l.id}>
                      {l.name}
                    </option>
                  ))}
                </select>
              </div>
            </div>

            <label className={uiStyles.checkboxRow}>
              <input
                type="checkbox"
                checked={trackStock}
                onChange={(e) => setTrackStock(e.target.checked)}
              />
              <span>
                <strong>Track stock</strong>
                <br />
                <span className={uiStyles.hint}>
                  Off: treated as an always-available staple (salt, water) — never counted, never
                  consumed by cooking, never added to shopping lists.
                </span>
              </span>
            </label>

            <div className={uiStyles.rowTrailing}>
              <button
                type="submit"
                className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
                disabled={createMutation.isPending}
              >
                {createMutation.isPending ? 'Creating…' : 'Create product'}
              </button>
              <Link to="/pantry" className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}>
                Cancel
              </Link>
            </div>
          </form>
        )}
      </Card>
    </div>
  );
}
