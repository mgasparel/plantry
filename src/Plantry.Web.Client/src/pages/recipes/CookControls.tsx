import { useId, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { catalogApi, type CatalogSearchProductDto } from '../../api/slice2';
import { useDebounced } from './RecipeShared';
import css from './RecipeCook.module.css';

const glyphs = {
  plus: 'M12 5v14M5 12h14',
  minus: 'M5 12h14',
  chevron: 'M9 18l6-6-6-6',
  clock: 'M12 7.5V12l3 2',
  info: 'M12 8h.01M12 12v4',
  sparkle: 'M12 3l1.6 5.4L19 10l-5.4 1.6L12 17l-1.6-5.4L5 10l5.4-1.6L12 3Z',
  check: 'M20 6 9 17l-5-5',
  alert:
    'M12 9v4M12 17h.01M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0Z',
  flame:
    'M8.5 14c0 4 2 6.5 5.5 6.5 3 0 5.5-2.7 5.5-6C19.5 9 16 6 14 3.5c0 3.5-2 5.5-3.5 5.5-1.5 0-2.5-1-2.5-2.5C7 8.5 5 11 5 14c0 2 .9 3.8 2.5 4.5',
};
export function Icon({ name }: { name: keyof typeof glyphs }) {
  return (
    <svg
      className={css.icon}
      aria-hidden="true"
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={['plus', 'minus', 'chevron'].includes(name) ? 2 : 1.8}
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      {name === 'clock' && <circle cx="12" cy="12" r="8.5" />}
      {name === 'info' && <circle cx="12" cy="12" r="9" />}
      <path d={glyphs[name]} />
    </svg>
  );
}
export const smallButton = [css.btn, css.btnGhost, css.btnSm].join(' ');
export function CookCard({
  title,
  subtitle,
  action,
  className = '',
  children,
}: {
  title: string;
  subtitle: ReactNode;
  action?: ReactNode;
  className?: string;
  children: ReactNode;
}) {
  return (
    <section className={css.card + ' ' + className}>
      <header className={css.cardHead}>
        <div>
          <h2 className={css.cardHeadTitle}>{title}</h2>
          <p className={css.cardHeadSub}>{subtitle}</p>
        </div>
        {action}
      </header>
      {children}
    </section>
  );
}

export function Stepper({
  label,
  value,
  disabled,
  max,
  min = 0,
  onChange,
}: {
  label: string;
  value: string;
  disabled?: boolean;
  max?: number;
  min?: number;
  onChange: (value: string) => void;
}) {
  function set(next: string) {
    onChange(max != null && Number(next) > max ? String(max) : next);
  }
  function adjust(delta: number) {
    set(String(Math.max(0, Number(value) + delta)));
  }
  return (
    <div className={css.stepper}>
      <button
        type="button"
        className={css.stepperBtn}
        aria-label="Decrease"
        disabled={disabled}
        onClick={() => adjust(-1)}
      >
        <Icon name="minus" />
      </button>
      <input
        type="number"
        className={css.stepperVal}
        aria-label={label}
        disabled={disabled}
        required
        min={min}
        max={max}
        step="any"
        value={value}
        onChange={(e) => set(e.target.value)}
        onKeyDown={(e) => {
          // Editing an ingredient must not implicitly confirm the entire cook.
          if (e.key === 'Enter') e.preventDefault();
        }}
      />
      <button
        type="button"
        className={css.stepperBtn}
        aria-label="Increase"
        disabled={disabled || (max != null && Number(value) >= max)}
        onClick={() => adjust(1)}
      >
        <Icon name="plus" />
      </button>
    </div>
  );
}

// Both Cook pickers use the same search-only menu. Enter selects a result and never submits the cook.
export function CookProductSearch({
  onPick,
  leftovers = false,
}: {
  onPick: (product: CatalogSearchProductDto) => void;
  leftovers?: boolean;
}) {
  const id = useId();
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [index, setIndex] = useState(-1);
  const q = useDebounced(query.trim());
  const ready = q !== '' && q === query.trim();
  const { data, isLoading, isError } = useQuery({
    queryKey: ['catalog', 'cook-search', q, leftovers],
    queryFn: () => catalogApi.searchProducts({ q, stockableOnly: leftovers, mode: 'fuzzy' }),
    enabled: open && ready,
  });
  const products = ready ? (data?.items.filter((p) => !leftovers || p.trackStock) ?? []) : [];
  const label = leftovers ? 'Search pantry items' : 'Search products to add';
  function choose(product: CatalogSearchProductDto) {
    setQuery(product.name);
    setIndex(-1);
    setOpen(false);
    onPick(product);
  }
  function move(delta: number) {
    setOpen(true);
    if (!products.length) return;
    const next =
      index === -1 && delta === -1
        ? products.length - 1
        : (index + delta + products.length) % products.length;
    setIndex(next);
    document.getElementById(id + '-' + next)?.scrollIntoView?.({ block: 'nearest' });
  }
  return (
    <div className={css.search}>
      <input
        type="text"
        role="combobox"
        aria-expanded={open}
        aria-controls={open ? id : undefined}
        aria-autocomplete="list"
        autoComplete="off"
        aria-label={label}
        placeholder={label + '…'}
        className={css.fieldInput}
        aria-activedescendant={open && products[index] ? id + '-' + index : undefined}
        value={query}
        onChange={(e) => {
          setQuery(e.target.value);
          setOpen(true);
          setIndex(-1);
        }}
        onFocus={() => setOpen(true)}
        onClick={() => setOpen(true)}
        onBlur={() => {
          setOpen(false);
          setIndex(-1);
        }}
        onKeyDown={(e) => {
          if (e.key === 'Enter') {
            e.preventDefault();
            const item = products[index] ?? products[0];
            if (open && item) choose(item);
          } else if (e.key === 'Escape') {
            setOpen(false);
            setIndex(-1);
          } else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            move(e.key === 'ArrowDown' ? 1 : -1);
          }
        }}
      />
      {open && (
        <ul
          role="listbox"
          aria-label={label}
          id={id}
          className={css.menu}
          onMouseDown={(e) => e.preventDefault()}
        >
          {isLoading && <li role="presentation">Searching…</li>}
          {isError && <li role="presentation">Search unavailable</li>}
          {products.map((product, i) => (
            <li
              key={product.id}
              role="option"
              aria-selected={index === i}
              id={id + '-' + i}
              onClick={() => choose(product)}
            >
              <span>{product.name}</span>
              {product.rankLabel && <span className={css.rk}>{product.rankLabel}</span>}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
