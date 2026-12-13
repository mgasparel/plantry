import { useEffect, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

export function CurrencySettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [currency, setCurrency] = useState('USD');
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const query = useQuery({
    queryKey: ['settings', 'currency'],
    queryFn: () => settingsApi.getCurrency(),
  });

  useEffect(() => {
    if (query.data) setCurrency(query.data.currency);
  }, [query.data]);

  const saveMutation = useMutation({
    mutationFn: () => settingsApi.updateCurrency(currency),
    onSuccess: (updated) => {
      queryClient.setQueryData(['settings', 'currency'], updated);
      setError(null);
      setSaved(true);
      showToast('Display currency updated.');
    },
    onError: (err) => {
      setSaved(false);
      setError(err instanceof ApiError ? err.message : 'Could not update currency.');
    },
  });

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Display currency"
        subtitle="New weekly budgets and bare-decimal prices use this currency. Previously saved amounts keep their original stored currency."
      />

      <Card>
        {query.isLoading ? (
          <p className={uiStyles.hint}>Loading currency…</p>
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
              <label className={uiStyles.label} htmlFor="settings-currency">
                Household currency
              </label>
              <select
                id="settings-currency"
                className={uiStyles.select}
                value={currency}
                onChange={(e) => {
                  setCurrency(e.target.value);
                  setSaved(false);
                }}
              >
                {(query.data?.options ?? []).map((opt) => (
                  <option key={opt.code} value={opt.code}>
                    {opt.label}
                  </option>
                ))}
              </select>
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
