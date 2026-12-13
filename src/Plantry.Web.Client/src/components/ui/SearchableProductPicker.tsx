import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { catalogApi, type CatalogSearchProductDto } from '../../api/slice2';
import { Badge, uiStyles } from './Primitives';

export function SearchableProductPicker({
  id,
  label,
  placeholder = 'Search products…',
  excludeId,
  stockableOnly,
  mode,
  selectedId,
  selectedName,
  onSelect,
}: {
  id: string;
  label: string;
  placeholder?: string;
  excludeId?: string;
  stockableOnly?: boolean;
  mode?: 'fuzzy' | 'contains';
  selectedId: string;
  selectedName: string;
  onSelect: (product: CatalogSearchProductDto | null) => void;
}) {
  const [query, setQuery] = useState(selectedName);
  const [open, setOpen] = useState(false);
  const wrapRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    setQuery(selectedName);
  }, [selectedName, selectedId]);

  useEffect(() => {
    const onDocClick = (e: MouseEvent) => {
      if (wrapRef.current && !wrapRef.current.contains(e.target as Node)) {
        setOpen(false);
      }
    };
    document.addEventListener('mousedown', onDocClick);
    return () => document.removeEventListener('mousedown', onDocClick);
  }, []);

  const searchQuery = useQuery({
    queryKey: ['catalog', 'search', query, excludeId, stockableOnly, mode],
    queryFn: () =>
      catalogApi.searchProducts({
        q: query.trim() || undefined,
        excludeId,
        stockableOnly,
        mode,
        limit: 20,
      }),
    enabled: open,
  });

  const items = searchQuery.data?.items ?? [];

  return (
    <div className={`${uiStyles.field} ${uiStyles.pickerWrap}`} ref={wrapRef}>
      <label className={uiStyles.label} htmlFor={id}>
        {label}
      </label>
      <input
        id={id}
        type="text"
        role="combobox"
        aria-expanded={open}
        aria-autocomplete="list"
        className={uiStyles.input}
        placeholder={placeholder}
        value={query}
        onFocus={() => setOpen(true)}
        onChange={(e) => {
          setQuery(e.target.value);
          setOpen(true);
          if (selectedId) onSelect(null);
        }}
      />
      {open && (
        <ul className={uiStyles.pickerMenu} role="listbox" aria-label={label}>
          {searchQuery.isLoading && (
            <li className={uiStyles.pickerOption}>Searching…</li>
          )}
          {!searchQuery.isLoading && items.length === 0 && (
            <li className={uiStyles.pickerOption}>No matching products</li>
          )}
          {items.map((item) => (
            <li key={item.id} role="option" aria-selected={item.id === selectedId}>
              <button
                type="button"
                className={uiStyles.pickerOption}
                onClick={() => {
                  onSelect(item);
                  setQuery(item.name);
                  setOpen(false);
                }}
              >
                <span>{item.name}</span>
                <span style={{ display: 'inline-flex', gap: 6, alignItems: 'center' }}>
                  <Badge tone="neutral">{item.defaultUnitCode}</Badge>
                  {item.rankLabel && <Badge tone="accent">{item.rankLabel}</Badge>}
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
