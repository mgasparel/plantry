import { Link } from 'react-router-dom';
import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi, type SettingsTagsResponse, type UpdateTagRequest } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

const tagsKey = ['settings', 'tags'] as const;
const TAG_CATEGORIES = ['Diet', 'Protein', 'Flavor', 'Cuisine'] as const;

export function TagsSettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [newName, setNewName] = useState('');
  const [newCategory, setNewCategory] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [draftNames, setDraftNames] = useState<Record<string, string>>({});

  const query = useQuery({
    queryKey: tagsKey,
    queryFn: () => settingsApi.getTags(),
  });

  async function applySavedTags(updated: SettingsTagsResponse) {
    // A GET started before the save can finish later and replace the new list.
    await queryClient.cancelQueries({ queryKey: tagsKey, exact: true });
    queryClient.setQueryData(tagsKey, updated);
  }

  const createMutation = useMutation({
    mutationFn: () => settingsApi.createTag(newName.trim(), newCategory || null),
    onSuccess: async (updated) => {
      setNewName('');
      setNewCategory('');
      setError(null);
      await applySavedTags(updated);
      showToast('Tag added.');
    },
    onError: (err) => {
      setError(err instanceof ApiError ? err.message : 'Could not create tag.');
    },
  });

  const updateMutation = useMutation({
    mutationFn: ({ id, body }: { id: string; body: UpdateTagRequest }) =>
      settingsApi.updateTag(id, body),
    onSuccess: async (updated) => {
      setError(null);
      await applySavedTags(updated);
      showToast('Tag updated.');
    },
    onError: (err) => {
      setError(err instanceof ApiError ? err.message : 'Could not update tag.');
    },
  });

  const allTags = query.data?.tags ?? [];
  const activeTags = allTags.filter((t) => !t.isArchived);
  const archivedTags = allTags.filter((t) => t.isArchived);
  const gaps = query.data?.metadataGaps ?? [];

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Tags"
        subtitle="Manage recipe tags used for dietary preferences, filtering, and variety scoring."
      />

      {error && (
        <div className={uiStyles.errorBanner} role="alert">
          {error}
        </div>
      )}

      <Card
        title="Tags"
        badge={<Badge>{activeTags.length} active</Badge>}
        flush
        footer={
          <form
            onSubmit={(e: FormEvent) => {
              e.preventDefault();
              createMutation.mutate();
            }}
            className={uiStyles.inlineForm}
          >
            <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`}>
              <label className={uiStyles.label} htmlFor="new-tag-name">
                Add tag
              </label>
              <input
                id="new-tag-name"
                className={uiStyles.input}
                placeholder="e.g. Mediterranean"
                value={newName}
                onChange={(e) => setNewName(e.target.value)}
              />
            </div>
            <div className={uiStyles.field} style={{ width: 170 }}>
              <label className={uiStyles.label} htmlFor="new-tag-cat">
                Category
              </label>
              <select
                id="new-tag-cat"
                className={uiStyles.select}
                value={newCategory}
                onChange={(e) => setNewCategory(e.target.value)}
              >
                <option value="">No category</option>
                {TAG_CATEGORIES.map((c) => (
                  <option key={c} value={c}>
                    {c}
                  </option>
                ))}
              </select>
            </div>
            <button
              type="submit"
              className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
              disabled={!newName.trim() || createMutation.isPending}
            >
              Add tag
            </button>
          </form>
        }
      >
        {query.isLoading ? (
          <div className={uiStyles.cardBody}>
            <p className={uiStyles.hint}>Loading tags…</p>
          </div>
        ) : activeTags.length === 0 ? (
          <div className={uiStyles.emptyState}>
            <p>No active tags yet — add your first one below.</p>
          </div>
        ) : (
          <ul className={uiStyles.rowList}>
            {activeTags.map((tag) => {
              const currentDraft = draftNames[tag.id] ?? tag.name;
              return (
                <li key={tag.id} className={uiStyles.rowItem}>
                  <div className={uiStyles.rowMain}>
                    <input
                      aria-label={`Tag name for ${tag.name}`}
                      className={uiStyles.input}
                      style={{ maxWidth: 260 }}
                      value={currentDraft}
                      onChange={(e) =>
                        setDraftNames((prev) => ({ ...prev, [tag.id]: e.target.value }))
                      }
                      onBlur={() => {
                        const trimmed = currentDraft.trim();
                        if (trimmed && trimmed !== tag.name) {
                          updateMutation.mutate({ id: tag.id, body: { name: trimmed } });
                        } else {
                          setDraftNames((prev) => {
                            const next = { ...prev };
                            delete next[tag.id];
                            return next;
                          });
                        }
                      }}
                    />
                  </div>
                  <div className={uiStyles.rowTrailing}>
                    <select
                      aria-label={`Category for ${tag.name}`}
                      className={uiStyles.select}
                      style={{ width: 150 }}
                      value={tag.category ?? ''}
                      onChange={(e) =>
                        updateMutation.mutate({
                          id: tag.id,
                          body: {
                            updateCategory: true,
                            category: e.target.value || null,
                          },
                        })
                      }
                    >
                      <option value="">No category</option>
                      {TAG_CATEGORIES.map((c) => (
                        <option key={c} value={c}>
                          {c}
                        </option>
                      ))}
                    </select>
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                      disabled={updateMutation.isPending}
                      onClick={() => {
                        if (window.confirm(`Archive tag "${tag.name}"?`)) {
                          updateMutation.mutate({ id: tag.id, body: { isArchived: true } });
                        }
                      }}
                    >
                      Archive
                    </button>
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </Card>

      <Card
        title="Recipe metadata"
        subtitle="Meal plan variety works best when active recipes declare both a Protein and a Cuisine tag."
        badge={<Badge tone={gaps.length === 0 ? 'success' : 'warning'}>{gaps.length} incomplete</Badge>}
        flush
      >
        {gaps.length === 0 ? (
          <div className={uiStyles.cardBody}>
            <p className={uiStyles.hint}>Protein and cuisine metadata are covered.</p>
          </div>
        ) : (
          <ul className={uiStyles.rowList}>
            {gaps.map((gap) => (
              <li key={gap.recipeId} className={uiStyles.rowItem}>
                <div className={uiStyles.rowMain}>
                  <span className={uiStyles.rowPrimary}>{gap.name}</span>
                  <div>
                    <Badge tone="warning">
                      Missing {gap.missingCategories.join(' and ')}
                    </Badge>
                  </div>
                </div>
                <Link
                  to={`/recipes/${gap.recipeId}/edit`}
                  className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                >
                  Edit recipe →
                </Link>
              </li>
            ))}
          </ul>
        )}
      </Card>

      {archivedTags.length > 0 && (
        <Card title="Archived" badge={<Badge>{archivedTags.length}</Badge>} flush>
          <ul className={uiStyles.rowList}>
            {archivedTags.map((tag) => (
              <li key={tag.id} className={uiStyles.rowItem}>
                <div className={uiStyles.rowPrimary}>
                  <span>{tag.name}</span>
                  {tag.category && <Badge>{tag.category}</Badge>}
                </div>
                <button
                  type="button"
                  className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                  disabled={updateMutation.isPending}
                  onClick={() =>
                    updateMutation.mutate({ id: tag.id, body: { isArchived: false } })
                  }
                >
                  Restore
                </button>
              </li>
            ))}
          </ul>
        </Card>
      )}
    </div>
  );
}
