import { useState, type FormEvent } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { pantryApi, type PantryListItemDto } from '../../api/slice3';
import { type CatalogSearchProductDto } from '../../api/slice2';
import { ApiError } from '../../api/client';
import {
  Badge,
  Card,
  PageHeader,
  SegmentedControl,
  Sheet,
  uiStyles,
  type BadgeTone,
} from '../../components/ui/Primitives';
import { SearchableProductPicker } from '../../components/ui/SearchableProductPicker';
import { useToast } from '../../components/ui/ToastContext';
import styles from './PantryPage.module.css';

const SCOPE_OPTIONS = [
  { value: 'instock', label: 'In stock' },
  { value: 'everything', label: 'Everything' },
] as const;

const EXPIRY_OPTIONS = [
  { value: '', label: 'All' },
  { value: 'soon', label: 'Expiring soon' },
  { value: 'expired', label: 'Expired' },
] as const;

const DIMENSIONS = ['Mass', 'Volume', 'Count'] as const;

function expiryBadgeTone(tier?: string | null): BadgeTone {
  if (tier === 'urgent') return 'danger';
  if (tier === 'soon') return 'warning';
  return 'success';
}

function formatQty(value: number | string): string {
  const num = Number(value);
  return Number.isNaN(num) ? String(value) : parseFloat(num.toFixed(3)).toString();
}

function formatShortDate(iso: string): string {
  const [y, m, d] = iso.split('-').map(Number);
  if (!y || !m || !d) return iso;
  return new Date(y, m - 1, d).toLocaleDateString(undefined, { day: 'numeric', month: 'short' });
}

export function PantryPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const navigate = useNavigate();
  const { search, hash } = useLocation();
  const params = new URLSearchParams(search);
  const scopeKeys = Array.from(params.keys()).filter((key) => key.toLowerCase() === 'scope');
  const scope = params.get(scopeKeys[0] ?? 'scope')?.toLowerCase() === 'everything' ? 'everything' : 'instock';
  function setScope(next: 'everything' | 'instock') {
    for (const key of scopeKeys) params.delete(key);
    params.set('scope', next);
    navigate({ search: params.toString(), hash });
  }
  const [q, setQ] = useState('');
  const [expiry, setExpiry] = useState<'' | 'soon' | 'expired'>('');
  const [category, setCategory] = useState('');
  const [location, setLocation] = useState('');
  const [hideVariants, setHideVariants] = useState(false);
  const [produced, setProduced] = useState(false);
  const [sort, setSort] = useState<string>('');
  const [desc, setDesc] = useState(false);

  // Add stock sheet state
  const [addOpen, setAddOpen] = useState(false);
  const [pickedProduct, setPickedProduct] = useState<CatalogSearchProductDto | null>(null);
  const [addQty, setAddQty] = useState('');
  const [addUnitId, setAddUnitId] = useState('');
  const [addLocationId, setAddLocationId] = useState('');
  const [addExpiry, setAddExpiry] = useState('');
  const [addError, setAddError] = useState<string | null>(null);

  const listQuery = useQuery({
    queryKey: ['pantry', 'list', scope, q, expiry, category, location, hideVariants, produced, sort, desc],
    queryFn: () =>
      pantryApi.list({
        scope,
        q: q.trim() || undefined,
        expiry: expiry || undefined,
        category: category || undefined,
        location: location || undefined,
        hideVariants,
        produced,
        sort: sort || undefined,
        desc,
      }),
  });

  const optionsQuery = useQuery({
    queryKey: ['pantry', 'add-stock-options'],
    queryFn: () => pantryApi.getAddStockOptions(),
    enabled: addOpen,
  });

  const addMutation = useMutation({
    mutationFn: () =>
      pantryApi.addStock({
        productId: pickedProduct?.id ?? '',
        quantity: Number(addQty),
        unitId: addUnitId,
        locationId: addLocationId,
        expiryDate: addExpiry.trim() || null,
      }),
    onSuccess: () => {
      setAddOpen(false);
      setPickedProduct(null);
      setAddQty('');
      setAddUnitId('');
      setAddLocationId('');
      setAddExpiry('');
      setAddError(null);
      void queryClient.invalidateQueries({ queryKey: ['pantry'] });
      void queryClient.invalidateQueries({ queryKey: ['today'] });
      showToast('Stock added.');
    },
    onError: (err) => {
      setAddError(err instanceof ApiError ? err.message : 'Could not add stock.');
    },
  });

  const toggleSort = (key: string) => {
    if (sort === key) {
      setDesc((prev) => !prev);
    } else {
      setSort(key);
      setDesc(false);
    }
  };

  const sortArrow = (key: string) => (sort === key ? (desc ? ' ↓' : ' ↑') : '');

  const data = listQuery.data;
  const items = data?.items ?? [];

  return (
    <div className={uiStyles.page} style={{ maxWidth: 1120 }}>
      <PageHeader
        title="Pantry"
        subtitle="Everything your household has on hand."
        actions={
          <>
            <Link to="/catalog/products/create" className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}>
              New product
            </Link>
            <button
              type="button"
              className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
              onClick={() => {
                setAddError(null);
                setAddOpen(true);
              }}
            >
              Add stock
            </button>
          </>
        }
      />

      <Card>
        <div className={styles.toolbar}>
          <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`} style={{ maxWidth: 320 }}>
            <label className={uiStyles.label} htmlFor="pantry-search">
              Search
            </label>
            <input
              id="pantry-search"
              type="search"
              className={uiStyles.input}
              placeholder="Filter products…"
              value={q}
              onChange={(e) => setQ(e.target.value)}
            />
          </div>

          <SegmentedControl
            ariaLabel="Pantry scope"
            value={scope}
            options={SCOPE_OPTIONS}
            onChange={setScope}
          />
        </div>

        <div className={styles.filterBar}>
          <SegmentedControl
            ariaLabel="Expiry filter"
            value={expiry}
            options={EXPIRY_OPTIONS}
            onChange={setExpiry}
          />

          <select
            aria-label="Category filter"
            className={uiStyles.select}
            style={{ width: 170 }}
            value={category}
            onChange={(e) => setCategory(e.target.value)}
          >
            <option value="">All categories</option>
            {(data?.categories ?? []).map((c) => (
              <option key={c} value={c}>
                {c}
              </option>
            ))}
          </select>

          <select
            aria-label="Location filter"
            className={uiStyles.select}
            style={{ width: 170 }}
            value={location}
            onChange={(e) => setLocation(e.target.value)}
          >
            <option value="">All locations</option>
            {(data?.locations ?? []).map((l) => (
              <option key={l} value={l}>
                {l}
              </option>
            ))}
          </select>

          <label className={uiStyles.checkboxRow} style={{ alignItems: 'center' }}>
            <input
              type="checkbox"
              checked={hideVariants}
              onChange={(e) => setHideVariants(e.target.checked)}
            />
            <span>Hide variants</span>
          </label>

          <label className={uiStyles.checkboxRow} style={{ alignItems: 'center' }}>
            <input
              type="checkbox"
              checked={produced}
              onChange={(e) => setProduced(e.target.checked)}
            />
            <span>Produced only</span>
          </label>
        </div>
      </Card>

      <Card flush>
        {listQuery.isLoading ? (
          <div className={uiStyles.cardBody}>
            <p className={uiStyles.hint}>Loading pantry…</p>
          </div>
        ) : items.length === 0 ? (
          <div className={uiStyles.emptyState}>
            <p>Nothing here yet — add your first item with the Add stock button above.</p>
          </div>
        ) : (
          <div className={styles.tableWrap}>
            <table className={styles.table}>
              <thead>
                <tr>
                  <th>
                    <button type="button" className={styles.sortBtn} onClick={() => toggleSort('name')}>
                      Name{sortArrow('name')}
                    </button>
                  </th>
                  <th>
                    <button type="button" className={styles.sortBtn} onClick={() => toggleSort('category')}>
                      Category{sortArrow('category')}
                    </button>
                  </th>
                  <th>
                    <button type="button" className={styles.sortBtn} onClick={() => toggleSort('location')}>
                      Location{sortArrow('location')}
                    </button>
                  </th>
                  <th>
                    <button type="button" className={styles.sortBtn} onClick={() => toggleSort('kind')}>
                      Kind{sortArrow('kind')}
                    </button>
                  </th>
                  <th className={styles.alignEnd}>
                    <button type="button" className={styles.sortBtn} onClick={() => toggleSort('qty')}>
                      Quantity{sortArrow('qty')}
                    </button>
                  </th>
                  <th>
                    <button type="button" className={styles.sortBtn} onClick={() => toggleSort('expiry')}>
                      Expiry{sortArrow('expiry')}
                    </button>
                  </th>
                  <th className={styles.alignEnd}>Edit</th>
                </tr>
              </thead>
              <tbody>
                {items.map((item: PantryListItemDto) => (
                  <tr key={item.productId} className={item.isStocked ? undefined : styles.mutedRow}>
                    <td>
                      <div className={uiStyles.rowPrimary}>
                        {item.isArchived ? (
                          <>
                            <Link to={`/catalog/products/${item.productId}`}>{item.name}</Link>
                            <Badge tone="neutral">Archived</Badge>
                          </>
                        ) : (
                          <Link to={`/pantry/products/${item.productId}`}>{item.name}</Link>
                        )}
                      </div>
                    </td>
                    <td>{item.categoryName ?? <span className={uiStyles.hint}>—</span>}</td>
                    <td>{item.locationDisplay ?? <span className={uiStyles.hint}>—</span>}</td>
                    <td>
                      {item.isParent ? (
                        <Badge tone="info">Parent</Badge>
                      ) : item.isVariant ? (
                        <Badge tone="neutral">Variant</Badge>
                      ) : (
                        <span className={uiStyles.hint}>—</span>
                      )}
                    </td>
                    <td className={styles.alignEnd}>
                      {item.isStocked ? (
                        <span className={uiStyles.mono}>
                          {formatQty(item.totalQuantity)} {item.displayUnitCode}
                        </span>
                      ) : (
                        <span className={uiStyles.hint}>Not stocked</span>
                      )}
                    </td>
                    <td>
                      {!item.soonestExpiry ? (
                        <span className={uiStyles.hint}>—</span>
                      ) : item.expiryLabel ? (
                        <Badge tone={expiryBadgeTone(item.expiryTier)}>{item.expiryLabel}</Badge>
                      ) : (
                        <span className={uiStyles.hint}>{formatShortDate(item.soonestExpiry)}</span>
                      )}
                    </td>
                    <td className={styles.alignEnd}>
                      <Link
                        to={`/catalog/products/${item.productId}`}
                        className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                        aria-label={`Edit ${item.name} in catalog`}
                      >
                        Edit
                      </Link>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>

      <Sheet open={addOpen} title="Add stock" onClose={() => setAddOpen(false)}>
        <form
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            setAddError(null);
            if (!pickedProduct) {
              setAddError('Choose a product.');
              return;
            }
            addMutation.mutate();
          }}
          className={uiStyles.cardBody}
          style={{ padding: 0 }}
        >
          {addError && (
            <div className={uiStyles.errorBanner} role="alert">
              {addError}
            </div>
          )}

          <SearchableProductPicker
            id="add-stock-product"
            label="Product"
            stockableOnly
            mode="contains"
            selectedId={pickedProduct?.id ?? ''}
            selectedName={pickedProduct?.name ?? ''}
            onSelect={(picked) => {
              setPickedProduct(picked);
              if (picked) {
                setAddUnitId(picked.defaultUnitId);
                if (picked.defaultLocationId) setAddLocationId(picked.defaultLocationId);
              }
            }}
          />

          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="add-stock-qty">
              Quantity
            </label>
            <input
              id="add-stock-qty"
              type="number"
              step="any"
              min="0.000001"
              required
              className={uiStyles.input}
              value={addQty}
              onChange={(e) => setAddQty(e.target.value)}
            />
          </div>

          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="add-stock-unit">
              Unit
            </label>
            <select
              id="add-stock-unit"
              className={uiStyles.select}
              required
              value={addUnitId}
              onChange={(e) => setAddUnitId(e.target.value)}
            >
              <option value="">Choose a unit…</option>
              {DIMENSIONS.map((dim) => {
                const group = (optionsQuery.data?.units ?? []).filter((u) => u.dimension === dim);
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
            </select>
          </div>

          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="add-stock-location">
              Location
            </label>
            <select
              id="add-stock-location"
              className={uiStyles.select}
              required
              value={addLocationId}
              onChange={(e) => setAddLocationId(e.target.value)}
            >
              <option value="">Choose a location…</option>
              {(optionsQuery.data?.locations ?? []).map((l) => (
                <option key={l.id} value={l.id}>
                  {l.name}
                  {l.isFrozen ? ' ❄' : ''}
                </option>
              ))}
            </select>
          </div>

          <div className={uiStyles.field}>
            <label className={uiStyles.label} htmlFor="add-stock-expiry">
              Expiry date (optional)
            </label>
            <input
              id="add-stock-expiry"
              type="date"
              className={uiStyles.input}
              value={addExpiry}
              onChange={(e) => setAddExpiry(e.target.value)}
            />
            <span className={uiStyles.hint}>Leave blank to use the product&apos;s default.</span>
          </div>

          <button
            type="submit"
            className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
            disabled={addMutation.isPending}
          >
            {addMutation.isPending ? 'Adding…' : 'Add stock'}
          </button>
        </form>
      </Sheet>
    </div>
  );
}
