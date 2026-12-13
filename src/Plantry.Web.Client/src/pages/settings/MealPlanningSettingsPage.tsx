import { useEffect, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

function rebalanceWeights(
  changed: 'waste' | 'cost' | 'variety',
  nextValue: number,
  current: { waste: number; cost: number; variety: number },
): { waste: number; cost: number; variety: number } {
  const clamped = Math.max(0, Math.min(100, Math.round(nextValue)));
  const remaining = 100 - clamped;
  const others = (['waste', 'cost', 'variety'] as const).filter(
    (k): k is 'waste' | 'cost' | 'variety' => k !== changed,
  );
  const a = others[0]!;
  const b = others[1]!;
  const sumOthers = current[a] + current[b];

  let nextA: number;
  let nextB: number;
  if (sumOthers === 0) {
    nextA = Math.floor(remaining / 2);
    nextB = remaining - nextA;
  } else {
    nextA = Math.round((current[a] / sumOthers) * remaining);
    nextB = remaining - nextA;
  }

  return {
    ...current,
    [changed]: clamped,
    [a]: nextA,
    [b]: nextB,
  };
}

export function MealPlanningSettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [budget, setBudget] = useState('');
  const [weights, setWeights] = useState({ waste: 60, cost: 20, variety: 20 });
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const query = useQuery({
    queryKey: ['settings', 'meal-planning'],
    queryFn: () => settingsApi.getMealPlanning(),
  });

  useEffect(() => {
    if (!query.data) return;
    setBudget(query.data.budget != null ? String(query.data.budget) : '');
    setWeights({
      waste: Number(query.data.wasteWeight),
      cost: Number(query.data.costWeight),
      variety: Number(query.data.varietyWeight),
    });
  }, [query.data]);

  const saveMutation = useMutation({
    mutationFn: () =>
      settingsApi.updateMealPlanning({
        budget: budget.trim() === '' || Number(budget) <= 0 ? null : Number(budget),
        wasteWeight: weights.waste,
        costWeight: weights.cost,
        varietyWeight: weights.variety,
      }),
    onSuccess: (updated) => {
      queryClient.setQueryData(['settings', 'meal-planning'], updated);
      setError(null);
      setSaved(true);
      showToast('Meal planning defaults saved.');
    },
    onError: (err) => {
      setSaved(false);
      setError(err instanceof ApiError ? err.message : 'Could not save planning defaults.');
    },
  });

  const currency = query.data?.currency ?? 'USD';

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Meal planning defaults"
        subtitle="Set the household-wide weekly budget and priorities used when generating meal plans. Individual weeks can override these."
      />

      <Card>
        {query.isLoading ? (
          <p className={uiStyles.hint}>Loading planning defaults…</p>
        ) : (
          <form
            onSubmit={(e: FormEvent) => {
              e.preventDefault();
              saveMutation.mutate();
            }}
            className={uiStyles.cardBody}
            style={{ padding: 0 }}
          >
            {error && (
              <div className={uiStyles.errorBanner} role="alert">
                {error}
              </div>
            )}

            <div className={uiStyles.field} style={{ maxWidth: 260 }}>
              <label className={uiStyles.label} htmlFor="mp-budget">
                Weekly budget ({currency})
              </label>
              <input
                id="mp-budget"
                type="number"
                min={0}
                step={5}
                className={uiStyles.input}
                placeholder="No budget limit"
                value={budget}
                onChange={(e) => {
                  setBudget(e.target.value);
                  setSaved(false);
                }}
              />
              <span className={uiStyles.hint}>Leave blank or 0 for no default budget cap.</span>
            </div>

            <div className={uiStyles.field}>
              <span className={uiStyles.label}>Priority balance (always sums to 100%)</span>
              <div
                aria-hidden="true"
                style={{
                  display: 'flex',
                  height: 12,
                  borderRadius: 9999,
                  overflow: 'hidden',
                  border: '1px solid var(--color-border)',
                  marginBottom: 8,
                }}
              >
                <div style={{ width: `${weights.waste}%`, background: 'oklch(0.62 0.13 150)' }} />
                <div style={{ width: `${weights.cost}%`, background: 'oklch(0.68 0.14 70)' }} />
                <div style={{ width: `${weights.variety}%`, background: 'oklch(0.60 0.13 255)' }} />
              </div>

              <div className={uiStyles.formGrid}>
                <div className={uiStyles.field}>
                  <label className={uiStyles.label} htmlFor="w-waste">
                    Reduce waste: {weights.waste}%
                  </label>
                  <input
                    id="w-waste"
                    type="range"
                    min={0}
                    max={100}
                    value={weights.waste}
                    onChange={(e) => {
                      setWeights((w) => rebalanceWeights('waste', Number(e.target.value), w));
                      setSaved(false);
                    }}
                  />
                </div>
                <div className={uiStyles.field}>
                  <label className={uiStyles.label} htmlFor="w-cost">
                    Save money: {weights.cost}%
                  </label>
                  <input
                    id="w-cost"
                    type="range"
                    min={0}
                    max={100}
                    value={weights.cost}
                    onChange={(e) => {
                      setWeights((w) => rebalanceWeights('cost', Number(e.target.value), w));
                      setSaved(false);
                    }}
                  />
                </div>
                <div className={uiStyles.field}>
                  <label className={uiStyles.label} htmlFor="w-variety">
                    Variety: {weights.variety}%
                  </label>
                  <input
                    id="w-variety"
                    type="range"
                    min={0}
                    max={100}
                    value={weights.variety}
                    onChange={(e) => {
                      setWeights((w) => rebalanceWeights('variety', Number(e.target.value), w));
                      setSaved(false);
                    }}
                  />
                </div>
              </div>
            </div>

            <div className={uiStyles.rowTrailing}>
              <button
                type="submit"
                className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
                disabled={saveMutation.isPending}
              >
                {saveMutation.isPending ? 'Saving…' : 'Save defaults'}
              </button>
              <button
                type="button"
                className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}
                onClick={() => {
                  setBudget('');
                  setWeights({ waste: 60, cost: 20, variety: 20 });
                  setSaved(false);
                }}
              >
                Reset
              </button>
              {saved && <Badge tone="success">Defaults saved</Badge>}
            </div>
          </form>
        )}
      </Card>
    </div>
  );
}
