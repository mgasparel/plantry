import { useEffect, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import {
  Badge,
  Card,
  PageHeader,
  SegmentedControl,
  uiStyles,
} from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

const AI_OPTIONS = [
  { value: 'on', label: 'On' },
  { value: 'off', label: 'Off' },
] as const;

export function AiSettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [enabled, setEnabled] = useState(true);
  const [saved, setSaved] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const query = useQuery({
    queryKey: ['settings', 'ai'],
    queryFn: () => settingsApi.getAi(),
  });

  useEffect(() => {
    if (query.data) setEnabled(query.data.enabled);
  }, [query.data]);

  const saveMutation = useMutation({
    mutationFn: () => settingsApi.updateAi(enabled),
    onSuccess: (updated) => {
      queryClient.setQueryData(['settings', 'ai'], updated);
      setError(null);
      setSaved(true);
      showToast('AI assistance setting saved.');
    },
    onError: (err) => {
      setSaved(false);
      setError(err instanceof ApiError ? err.message : 'Could not save AI setting.');
    },
  });

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="AI assistance"
        subtitle="Control optional assistive-AI suggestions across recipes and unit conversions."
      />

      <Card>
        {query.isLoading ? (
          <p className={uiStyles.hint}>Loading AI setting…</p>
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

            <div className={uiStyles.field}>
              <span className={uiStyles.label}>Assistive AI</span>
              <div>
                <SegmentedControl
                  ariaLabel="Assistive AI"
                  value={enabled ? 'on' : 'off'}
                  options={AI_OPTIONS}
                  onChange={(v) => {
                    setEnabled(v === 'on');
                    setSaved(false);
                  }}
                />
              </div>
            </div>

            <div className={uiStyles.field}>
              <span className={uiStyles.label}>Features governed by this switch</span>
              <ul style={{ paddingLeft: 20, fontSize: '0.875rem', color: 'var(--color-text-muted)' }}>
                <li>Recipe tag suggestions during authoring</li>
                <li>Diet-tag contradiction nudges when editing recipes</li>
                <li>Provisional weight-to-volume recipe unit conversions</li>
                <li>Provisional weight-to-each receipt review conversions</li>
              </ul>
              <p className={uiStyles.hint}>
                Receipt scanning is separate and remains available whenever you choose to scan a
                receipt.
              </p>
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
