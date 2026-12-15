import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

const currencyKey = ['settings', 'currency'];

export function CurrencySettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [draft, setDraft] = useState<string | null>(null);
  const query = useQuery({
    queryKey: currencyKey,
    queryFn: () => settingsApi.getCurrency(),
  });

  const saveMutation = useMutation({
    mutationFn: (currency: string) => settingsApi.updateCurrency(currency),
    onSuccess: async (updated) => {
      // A refetch started before the write must not replace the confirmed response.
      await queryClient.cancelQueries({ queryKey: currencyKey });
      queryClient.setQueryData(currencyKey, updated);
      setDraft(null);
      showToast('Display currency updated.');
    },
  });

  const currency = draft ?? query.data?.currency;

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Display currency"
        subtitle="New weekly budgets and bare-decimal prices use this currency. Previously saved amounts keep their original stored currency."
      />

      <Card>
        {query.isPending ? (
          <p className={uiStyles.hint}>Loading currency…</p>
        ) : !query.data || currency === undefined ? (
          <p className={uiStyles.errorBanner} role="alert">Could not load currency.</p>
        ) : (
          <form
            onSubmit={(e: FormEvent) => {
              e.preventDefault();
              saveMutation.mutate(currency);
            }}
            className={uiStyles.cardBody}
            style={{ padding: 0 }}
          >
            {saveMutation.isError && (
              <div className={uiStyles.errorBanner} role="alert">
                {saveMutation.error instanceof ApiError ? saveMutation.error.message : 'Could not update currency.'}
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
                disabled={saveMutation.isPending}
                onChange={(e) => {
                  setDraft(e.target.value === query.data.currency ? null : e.target.value);
                  saveMutation.reset();
                }}
              >
                {query.data.options.map((opt) => (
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
              {saveMutation.isSuccess && saveMutation.data.currency === currency && (
                <Badge tone="success">Setting saved</Badge>
              )}
            </div>
          </form>
        )}
      </Card>
    </div>
  );
}
