import { useEffect, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

export function PantrySettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [days, setDays] = useState('7');
  const [defaultLocationId, setDefaultLocationId] = useState('');
  const [defaultProducedCategoryId, setDefaultProducedCategoryId] = useState('');
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const query = useQuery({
    queryKey: ['settings', 'pantry'],
    queryFn: () => settingsApi.getPantry(),
  });

  useEffect(() => {
    if (!query.data) return;
    setDays(String(query.data.expiringSoonDays));
    setDefaultLocationId(query.data.defaultLocationId ?? '');
    setDefaultProducedCategoryId(query.data.defaultProducedCategoryId ?? '');
  }, [query.data]);

  const saveMutation = useMutation({
    mutationFn: () =>
      settingsApi.updatePantry({
        expiringSoonDays: Number(days),
        defaultLocationId: defaultLocationId || null,
        defaultProducedCategoryId: defaultProducedCategoryId || null,
      }),
    onSuccess: (updated) => {
      queryClient.setQueryData(['settings', 'pantry'], updated);
      setError(null);
      setSaved(true);
      showToast('Pantry settings saved.');
    },
    onError: (err) => {
      setSaved(false);
      setError(err instanceof ApiError ? err.message : 'Could not save pantry settings.');
    },
  });

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Pantry settings"
        subtitle="Configure how early items flag as expiring soon and where cooked recipe yields are placed by default."
      />

      <Card>
        {query.isLoading ? (
          <p className={uiStyles.hint}>Loading pantry settings…</p>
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

            <div className={uiStyles.field} style={{ maxWidth: 320 }}>
              <label className={uiStyles.label} htmlFor="pantry-exp-days">
                Show items as expiring soon within (days)
              </label>
              <input
                id="pantry-exp-days"
                type="number"
                min={1}
                max={365}
                required
                className={uiStyles.input}
                value={days}
                onChange={(e) => {
                  setDays(e.target.value);
                  setSaved(false);
                }}
              />
            </div>

            <div className={uiStyles.field} style={{ maxWidth: 360 }}>
              <label className={uiStyles.label} htmlFor="pantry-default-loc">
                Default storage location
              </label>
              <select
                id="pantry-default-loc"
                className={uiStyles.select}
                value={defaultLocationId}
                onChange={(e) => {
                  setDefaultLocationId(e.target.value);
                  setSaved(false);
                }}
              >
                <option value="">None</option>
                {(query.data?.locations ?? []).map((loc) => (
                  <option key={loc.id} value={loc.id}>
                    {loc.name}
                  </option>
                ))}
              </select>
              <span className={uiStyles.hint}>
                Used to store cooked recipe yields when the yielded product has no default location
                of its own.
              </span>
            </div>

            <div className={uiStyles.field} style={{ maxWidth: 360 }}>
              <label className={uiStyles.label} htmlFor="pantry-produced-cat">
                Default category for automatically created produced products
              </label>
              <select
                id="pantry-produced-cat"
                className={uiStyles.select}
                value={defaultProducedCategoryId}
                onChange={(e) => {
                  setDefaultProducedCategoryId(e.target.value);
                  setSaved(false);
                }}
              >
                <option value="">None</option>
                {(query.data?.categories ?? []).map((cat) => (
                  <option key={cat.id} value={cat.id}>
                    {cat.name}
                  </option>
                ))}
              </select>
              <span className={uiStyles.hint}>
                Assigned when cooking auto-creates a recipe yield or leftover product.
              </span>
            </div>

            <div className={uiStyles.rowTrailing}>
              <button
                type="submit"
                className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
                disabled={saveMutation.isPending}
              >
                {saveMutation.isPending ? 'Saving…' : 'Save'}
              </button>
              {saved && <Badge tone="success">Setting saved</Badge>}
            </div>
          </form>
        )}
      </Card>
    </div>
  );
}
