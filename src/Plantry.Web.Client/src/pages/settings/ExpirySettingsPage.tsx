import { useEffect, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

export function ExpirySettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [afterFreezing, setAfterFreezing] = useState('90');
  const [afterThawing, setAfterThawing] = useState('3');
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const query = useQuery({
    queryKey: ['settings', 'expiry'],
    queryFn: () => settingsApi.getExpiry(),
  });

  useEffect(() => {
    if (!query.data) return;
    setAfterFreezing(String(query.data.afterFreezing));
    setAfterThawing(String(query.data.afterThawing));
  }, [query.data]);

  const saveMutation = useMutation({
    mutationFn: () => settingsApi.updateExpiry(Number(afterFreezing), Number(afterThawing)),
    onSuccess: (updated) => {
      queryClient.setQueryData(['settings', 'expiry'], updated);
      setError(null);
      setSaved(true);
      showToast('Expiry defaults saved.');
    },
    onError: (err) => {
      setSaved(false);
      setError(err instanceof ApiError ? err.message : 'Could not save expiry defaults.');
    },
  });

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Expiry defaults"
        subtitle={
          <>
            Household-wide fallback shelf life when moving lots into or out of a freezer. Looking
            for how many days ahead an item counts as expiring soon?{' '}
            <Link to="/settings/pantry">Open Pantry settings</Link>.
          </>
        }
      />

      <Card>
        {query.isLoading ? (
          <p className={uiStyles.hint}>Loading expiry defaults…</p>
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

            <div className={uiStyles.formGrid}>
              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="exp-freezing">
                  Default due-days after freezing
                </label>
                <input
                  id="exp-freezing"
                  type="number"
                  min={0}
                  max={3650}
                  required
                  className={uiStyles.input}
                  value={afterFreezing}
                  onChange={(e) => {
                    setAfterFreezing(e.target.value);
                    setSaved(false);
                  }}
                />
              </div>

              <div className={uiStyles.field}>
                <label className={uiStyles.label} htmlFor="exp-thawing">
                  Default due-days after thawing
                </label>
                <input
                  id="exp-thawing"
                  type="number"
                  min={0}
                  max={3650}
                  required
                  className={uiStyles.input}
                  value={afterThawing}
                  onChange={(e) => {
                    setAfterThawing(e.target.value);
                    setSaved(false);
                  }}
                />
              </div>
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
