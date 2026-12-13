import { useState } from 'react';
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

const STANCES = [
  { value: 'Required', label: 'Required' },
  { value: 'Preferred', label: 'Preferred' },
  { value: 'Neutral', label: 'Neutral' },
  { value: 'Disliked', label: 'Disliked' },
  { value: 'Restricted', label: 'Restricted' },
] as const;

type Stance = (typeof STANCES)[number]['value'];

export function PreferencesSettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();
  const [savedTagId, setSavedTagId] = useState<string | null>(null);

  const query = useQuery({
    queryKey: ['settings', 'preferences'],
    queryFn: () => settingsApi.getPreferences(),
  });

  const stanceMutation = useMutation({
    mutationFn: ({ tagId, stance }: { tagId: string; stance: Stance }) =>
      settingsApi.setPreferenceStance(tagId, stance),
    onSuccess: (updated, vars) => {
      queryClient.setQueryData(['settings', 'preferences'], updated);
      setSavedTagId(vars.tagId);
      window.setTimeout(
        () => setSavedTagId((prev) => (prev === vars.tagId ? null : prev)),
        1800,
      );
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not save preference.', 'error');
    },
  });

  const resetMutation = useMutation({
    mutationFn: () => settingsApi.resetPreferences(),
    onSuccess: (updated) => {
      queryClient.setQueryData(['settings', 'preferences'], updated);
      showToast('All preferences reset to neutral.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not reset preferences.', 'error');
    },
  });

  const data = query.data;
  const currentMember = data?.members.find((m) => m.userId === data.currentUserId);
  const setCount = Number(data?.setCount ?? 0);
  const totalTags = Number(data?.totalTags ?? 0);
  const neutralCount = Number(data?.neutralCount ?? 0);

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Dietary preferences"
        subtitle="Set your personal stance on food tags. Required and Restricted act as binding meal-plan rules."
      />

      {query.isLoading && (
        <Card>
          <p className={uiStyles.hint}>Loading preferences…</p>
        </Card>
      )}

      {data && data.groups.length === 0 && (
        <Card>
          <div className={uiStyles.emptyState}>
            <h2 className={uiStyles.emptyTitle}>No food tags are defined yet</h2>
            <p>Add tags when authoring recipes or in Settings → Tags.</p>
          </div>
        </Card>
      )}

      {data && data.groups.length > 0 && (
        <>
          <Card>
            <div
              style={{
                display: 'flex',
                flexWrap: 'wrap',
                alignItems: 'center',
                justifyContent: 'space-between',
                gap: 12,
              }}
            >
              <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 8 }}>
                {data.members.map((m) => {
                  const isYou = m.userId === data.currentUserId;
                  return (
                    <Badge key={m.userId} tone={isYou ? 'accent' : 'neutral'}>
                      {m.displayName} {isYou ? '(You)' : ''}
                    </Badge>
                  );
                })}
              </div>

              <div className={uiStyles.rowTrailing}>
                <span className={uiStyles.hint}>
                  {currentMember?.displayName ?? 'You'}: {setCount} of {totalTags} tags set ·{' '}
                  {neutralCount} neutral
                </span>
                <button
                  type="button"
                  className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                  disabled={setCount === 0 || resetMutation.isPending}
                  onClick={() => resetMutation.mutate()}
                >
                  Reset to neutral
                </button>
              </div>
            </div>
            <p className={uiStyles.hint}>
              Scale: <strong>Required · binding</strong> → Preferred → Neutral → Disliked →{' '}
              <strong>Restricted · binding</strong>
            </p>
          </Card>

          {data.groups.map((group) => (
            <Card
              key={group.category}
              title={group.category}
              badge={
                <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
                  <span
                    aria-hidden="true"
                    style={{
                      width: 10,
                      height: 10,
                      borderRadius: '9999px',
                      background:
                        group.categoryHue != null
                          ? `oklch(0.62 0.13 ${group.categoryHue})`
                          : 'var(--color-text-faint)',
                    }}
                  />
                  <Badge>{Number(group.setCount)} set</Badge>
                </span>
              }
              flush
            >
              <ul className={uiStyles.rowList}>
                {group.tags.map((tag) => (
                  <li key={tag.tagId} className={uiStyles.rowItem}>
                    <div className={uiStyles.rowPrimary}>
                      <span>{tag.name}</span>
                      {savedTagId === tag.tagId && <Badge tone="success">Saved</Badge>}
                    </div>
                    <SegmentedControl
                      ariaLabel={`Stance for ${tag.name}`}
                      value={tag.stance as Stance}
                      options={STANCES}
                      disabled={stanceMutation.isPending}
                      onChange={(stance) =>
                        stanceMutation.mutate({ tagId: tag.tagId, stance })
                      }
                    />
                  </li>
                ))}
              </ul>
            </Card>
          ))}
        </>
      )}
    </div>
  );
}
