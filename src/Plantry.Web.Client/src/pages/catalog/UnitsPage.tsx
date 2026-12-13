import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { catalogApi, type CatalogUnitDto } from '../../api/slice2';
import { ApiError } from '../../api/client';
import {
  Badge,
  Card,
  PageHeader,
  SegmentedControl,
  uiStyles,
} from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

const DIMENSIONS = ['Mass', 'Volume', 'Count'] as const;

const DISPLAY_STYLE_OPTIONS = [
  { value: 'Decimal', label: 'Decimal' },
  { value: 'Fraction', label: 'Fraction' },
] as const;

const UNIT_SYSTEM_OPTIONS = [
  { value: 'Unspecified', label: 'None' },
  { value: 'Metric', label: 'Metric' },
  { value: 'UsCustomary', label: 'US' },
] as const;

function formatFactor(value: number | string): string {
  const num = Number(value);
  if (Number.isNaN(num)) return String(value);
  return parseFloat(num.toFixed(6)).toString();
}

export function UnitsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [code, setCode] = useState('');
  const [name, setName] = useState('');
  const [dimension, setDimension] = useState<(typeof DIMENSIONS)[number]>('Mass');
  const [factorToBase, setFactorToBase] = useState('1');
  const [formError, setFormError] = useState<string | null>(null);

  const unitsQuery = useQuery({
    queryKey: ['catalog', 'units'],
    queryFn: () => catalogApi.listUnits(),
  });

  const createMutation = useMutation({
    mutationFn: () =>
      catalogApi.createUnit({
        code: code.trim(),
        name: name.trim(),
        dimension,
        factorToBase: dimension === 'Count' ? 1 : Number(factorToBase),
      }),
    onSuccess: () => {
      setCode('');
      setName('');
      setFactorToBase('1');
      setFormError(null);
      void queryClient.invalidateQueries({ queryKey: ['catalog', 'units'] });
      showToast('Unit added.');
    },
    onError: (err) => {
      setFormError(err instanceof ApiError ? err.message : 'Could not create unit.');
    },
  });

  const patchMutation = useMutation({
    mutationFn: ({
      id,
      displayStyle,
      unitSystem,
    }: {
      id: string;
      displayStyle?: string;
      unitSystem?: string;
    }) => catalogApi.updateUnit(id, { displayStyle: displayStyle ?? null, unitSystem: unitSystem ?? null }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['catalog', 'units'] });
      showToast('Unit updated.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not update unit.', 'error');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    setFormError(null);
    createMutation.mutate();
  };

  const units = unitsQuery.data?.units ?? [];
  const grouped = DIMENSIONS.map((dim) => ({
    dimension: dim,
    items: units.filter((u) => u.dimension === dim),
  }));

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/catalog"
        backLabel="Catalog"
        title="Units"
        subtitle="Configure measurement units, display formatting, and metric/US system labels."
      />

      {unitsQuery.isLoading && (
        <Card>
          <p className={uiStyles.hint}>Loading units…</p>
        </Card>
      )}

      {grouped.map(({ dimension: dim, items }) => (
        <Card key={dim} title={dim} badge={<Badge>{items.length}</Badge>} flush>
          {items.length === 0 ? (
            <div className={uiStyles.cardBody}>
              <p className={uiStyles.hint}>No {dim.toLowerCase()} units yet.</p>
            </div>
          ) : (
            <ul className={uiStyles.rowList}>
              {items.map((unit: CatalogUnitDto) => (
                <li key={unit.id} className={uiStyles.rowItem}>
                  <div className={uiStyles.rowMain}>
                    <div className={uiStyles.rowPrimary}>
                      <span>{unit.name}</span>
                      <Badge tone="neutral">
                        <span className={uiStyles.mono}>{unit.code}</span>
                      </Badge>
                      {unit.isBase && <Badge tone="accent">base</Badge>}
                    </div>
                    <span className={`${uiStyles.rowSecondary} ${uiStyles.mono}`}>
                      ×{formatFactor(unit.factorToBase)}
                    </span>
                  </div>
                  <div className={uiStyles.rowTrailing}>
                    <SegmentedControl
                      ariaLabel={`Display style for ${unit.name}`}
                      value={unit.displayStyle as 'Decimal' | 'Fraction'}
                      options={DISPLAY_STYLE_OPTIONS}
                      disabled={patchMutation.isPending}
                      onChange={(displayStyle) =>
                        patchMutation.mutate({ id: unit.id, displayStyle })
                      }
                    />
                    <SegmentedControl
                      ariaLabel={`Unit system for ${unit.name}`}
                      value={unit.unitSystem as 'Unspecified' | 'Metric' | 'UsCustomary'}
                      options={UNIT_SYSTEM_OPTIONS}
                      disabled={patchMutation.isPending}
                      onChange={(unitSystem) =>
                        patchMutation.mutate({ id: unit.id, unitSystem })
                      }
                    />
                  </div>
                </li>
              ))}
            </ul>
          )}
        </Card>
      ))}

      <Card title="Add unit">
        <form onSubmit={handleSubmit} className={uiStyles.cardBody} style={{ padding: 0 }}>
          {formError && (
            <div className={uiStyles.errorBanner} role="alert">
              {formError}
            </div>
          )}
          <div className={uiStyles.formGrid}>
            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="unit-code">
                Code
              </label>
              <input
                id="unit-code"
                className={uiStyles.input}
                maxLength={20}
                required
                placeholder="e.g. tbsp"
                value={code}
                onChange={(e) => setCode(e.target.value)}
              />
            </div>
            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="unit-name">
                Full name
              </label>
              <input
                id="unit-name"
                className={uiStyles.input}
                maxLength={100}
                required
                placeholder="e.g. Tablespoon"
                value={name}
                onChange={(e) => setName(e.target.value)}
              />
            </div>
            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="unit-dimension">
                Dimension
              </label>
              <select
                id="unit-dimension"
                className={uiStyles.select}
                value={dimension}
                onChange={(e) => {
                  const next = e.target.value as (typeof DIMENSIONS)[number];
                  setDimension(next);
                  if (next === 'Count') setFactorToBase('1');
                }}
              >
                {DIMENSIONS.map((d) => (
                  <option key={d} value={d}>
                    {d}
                  </option>
                ))}
              </select>
            </div>
            <div className={uiStyles.field}>
              <label className={uiStyles.label} htmlFor="unit-factor">
                Factor to base unit
              </label>
              <input
                id="unit-factor"
                type="number"
                step="any"
                min="0.000001"
                required
                disabled={dimension === 'Count'}
                className={uiStyles.input}
                value={dimension === 'Count' ? '1' : factorToBase}
                onChange={(e) => setFactorToBase(e.target.value)}
              />
              {dimension === 'Count' && (
                <span className={uiStyles.hint}>
                  Count units always have a factor of 1 — they don&apos;t scale against a base unit.
                </span>
              )}
            </div>
          </div>
          <div>
            <button
              type="submit"
              className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
              disabled={createMutation.isPending}
            >
              {createMutation.isPending ? 'Adding…' : 'Add unit'}
            </button>
          </div>
        </form>
      </Card>
    </div>
  );
}
