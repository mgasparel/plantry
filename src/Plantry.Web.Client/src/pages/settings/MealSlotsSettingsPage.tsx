import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

function summarizeAttendees(
  attendeeIds: ReadonlyArray<string>,
  members: ReadonlyArray<{ userId: string; displayName: string }>,
): string {
  if (attendeeIds.length === 0) return 'No one yet';
  if (members.length > 0 && attendeeIds.length === members.length) return 'Everyone';
  const matched = members.filter((m) => attendeeIds.includes(m.userId));
  if (matched.length === 1 && matched[0]) return `Just ${matched[0].displayName}`;
  if (matched.length === 2 && matched[0] && matched[1]) {
    return `${matched[0].displayName} & ${matched[1].displayName}`;
  }
  return `${attendeeIds.length} people`;
}

export function MealSlotsSettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [newLabel, setNewLabel] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [draftLabels, setDraftLabels] = useState<Record<string, string>>({});
  const [openAttendeesId, setOpenAttendeesId] = useState<string | null>(null);

  const query = useQuery({
    queryKey: ['settings', 'meal-slots'],
    queryFn: () => settingsApi.getMealSlots(),
  });

  const onSuccess = (updated: Awaited<ReturnType<typeof settingsApi.getMealSlots>>, msg?: string) => {
    setError(null);
    queryClient.setQueryData(['settings', 'meal-slots'], updated);
    if (msg) showToast(msg);
  };

  const onError = (err: unknown) => {
    setError(err instanceof ApiError ? err.message : 'Could not update meal slots.');
  };

  const addMutation = useMutation({
    mutationFn: () => settingsApi.createMealSlot(newLabel.trim()),
    onSuccess: (u) => {
      setNewLabel('');
      onSuccess(u, 'Meal slot added.');
    },
    onError,
  });

  const renameMutation = useMutation({
    mutationFn: ({ id, label }: { id: string; label: string }) =>
      settingsApi.renameMealSlot(id, label),
    onSuccess: (u) => onSuccess(u, 'Meal slot renamed.'),
    onError,
  });

  const reorderMutation = useMutation({
    mutationFn: (ids: string[]) => settingsApi.reorderMealSlots(ids),
    onSuccess: (u) => onSuccess(u, 'Meal slot order updated.'),
    onError,
  });

  const attendeesMutation = useMutation({
    mutationFn: ({ id, memberIds }: { id: string; memberIds: string[] }) =>
      settingsApi.setMealSlotAttendees(id, memberIds),
    onSuccess: (u) => onSuccess(u, 'Default attendees saved.'),
    onError,
  });

  const autoPlanMutation = useMutation({
    mutationFn: ({ id, enabled }: { id: string; enabled: boolean }) =>
      settingsApi.setMealSlotAutoPlan(id, enabled),
    onSuccess: (u) => onSuccess(u),
    onError,
  });

  const archiveMutation = useMutation({
    mutationFn: (id: string) => settingsApi.archiveMealSlot(id),
    onSuccess: (u) => onSuccess(u, 'Meal slot removed.'),
    onError,
  });

  const slots = query.data?.slots ?? [];
  const members = query.data?.members ?? [];

  const moveSlot = (index: number, delta: number) => {
    const target = index + delta;
    if (target < 0 || target >= slots.length) return;
    const next = [...slots];
    const [moved] = next.splice(index, 1);
    if (!moved) return;
    next.splice(target, 0, moved);
    reorderMutation.mutate(next.map((s) => s.id));
  };

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Meal slots"
        subtitle="Define the daily meal rows on your meal plan, who usually eats each meal, and which slots auto-plan fills."
      />

      {error && (
        <div className={uiStyles.errorBanner} role="alert">
          {error}
        </div>
      )}

      <Card
        title="Daily meals"
        badge={<Badge>{slots.length} slot{slots.length === 1 ? '' : 's'}</Badge>}
        flush
        footer={
          <form
            onSubmit={(e: FormEvent) => {
              e.preventDefault();
              addMutation.mutate();
            }}
            className={uiStyles.inlineForm}
          >
            <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`}>
              <label className={uiStyles.label} htmlFor="new-slot-label">
                Add a meal slot
              </label>
              <input
                id="new-slot-label"
                className={uiStyles.input}
                placeholder="e.g. Mid-day snack"
                value={newLabel}
                onChange={(e) => setNewLabel(e.target.value)}
              />
            </div>
            <button
              type="submit"
              className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
              disabled={!newLabel.trim() || addMutation.isPending}
            >
              Create
            </button>
          </form>
        }
      >
        {query.isLoading ? (
          <div className={uiStyles.cardBody}>
            <p className={uiStyles.hint}>Loading meal slots…</p>
          </div>
        ) : slots.length === 0 ? (
          <div className={uiStyles.emptyState}>
            <p>No meal slots configured yet.</p>
          </div>
        ) : (
          <ul className={uiStyles.rowList}>
            {slots.map((slot, idx) => {
              const labelValue = draftLabels[slot.id] ?? slot.label;
              const isAttendeesOpen = openAttendeesId === slot.id;
              return (
                <li key={slot.id} className={uiStyles.rowItem}>
                  <div className={uiStyles.rowMain}>
                    <div className={uiStyles.rowPrimary}>
                      <Badge tone="neutral">{Number(slot.ordinal) + 1}</Badge>
                      <input
                        aria-label={`Slot label for ${slot.label}`}
                        className={uiStyles.input}
                        style={{ maxWidth: 220 }}
                        value={labelValue}
                        onChange={(e) =>
                          setDraftLabels((prev) => ({ ...prev, [slot.id]: e.target.value }))
                        }
                        onBlur={() => {
                          const trimmed = labelValue.trim();
                          if (trimmed && trimmed !== slot.label) {
                            renameMutation.mutate({ id: slot.id, label: trimmed });
                          }
                        }}
                      />
                    </div>
                    {isAttendeesOpen && members.length > 0 && (
                      <div
                        style={{
                          marginTop: 8,
                          padding: 10,
                          borderRadius: 8,
                          border: '1px solid var(--color-border)',
                          background: 'var(--color-surface)',
                          display: 'flex',
                          flexWrap: 'wrap',
                          gap: 12,
                        }}
                      >
                        {members.map((m) => {
                          const checked = slot.defaultAttendees.includes(m.userId);
                          return (
                            <label key={m.userId} className={uiStyles.checkboxRow}>
                              <input
                                type="checkbox"
                                checked={checked}
                                onChange={(e) => {
                                  const next = e.target.checked
                                    ? [...slot.defaultAttendees, m.userId]
                                    : slot.defaultAttendees.filter((id) => id !== m.userId);
                                  attendeesMutation.mutate({ id: slot.id, memberIds: next });
                                }}
                              />
                              <span>{m.displayName}</span>
                            </label>
                          );
                        })}
                      </div>
                    )}
                  </div>

                  <div className={uiStyles.rowTrailing}>
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                      onClick={() =>
                        setOpenAttendeesId((prev) => (prev === slot.id ? null : slot.id))
                      }
                    >
                      {summarizeAttendees(slot.defaultAttendees, members)}
                    </button>

                    <label className={uiStyles.checkboxRow} style={{ alignItems: 'center' }}>
                      <input
                        type="checkbox"
                        checked={slot.includeInAutoPlan}
                        onChange={(e) =>
                          autoPlanMutation.mutate({ id: slot.id, enabled: e.target.checked })
                        }
                      />
                      <span style={{ fontSize: '0.75rem' }}>Auto-plan</span>
                    </label>

                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                      aria-label={`Move ${slot.label} up`}
                      disabled={idx === 0 || reorderMutation.isPending}
                      onClick={() => moveSlot(idx, -1)}
                    >
                      ↑
                    </button>
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                      aria-label={`Move ${slot.label} down`}
                      disabled={idx === slots.length - 1 || reorderMutation.isPending}
                      onClick={() => moveSlot(idx, 1)}
                    >
                      ↓
                    </button>
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                      disabled={archiveMutation.isPending}
                      onClick={() => archiveMutation.mutate(slot.id)}
                    >
                      Remove
                    </button>
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </Card>
    </div>
  );
}
