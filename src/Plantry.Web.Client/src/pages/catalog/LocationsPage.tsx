import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { catalogApi } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

export function LocationsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [name, setName] = useState('');
  const [type, setType] = useState<'Ambient' | 'Frozen'>('Ambient');
  const [formError, setFormError] = useState<string | null>(null);

  const locationsQuery = useQuery({
    queryKey: ['catalog', 'locations'],
    queryFn: () => catalogApi.listLocations(),
  });

  const createMutation = useMutation({
    mutationFn: () => catalogApi.createLocation({ name: name.trim(), type }),
    onSuccess: () => {
      setName('');
      setType('Ambient');
      setFormError(null);
      void queryClient.invalidateQueries({ queryKey: ['catalog', 'locations'] });
      showToast('Location added.');
    },
    onError: (err) => {
      setFormError(err instanceof ApiError ? err.message : 'Could not add location.');
    },
  });

  const archiveMutation = useMutation({
    mutationFn: (id: string) => catalogApi.archiveLocation(id),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['catalog', 'locations'] });
      showToast('Location removed.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not remove location.', 'error');
    },
  });

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    setFormError(null);
    createMutation.mutate();
  };

  const locations = locationsQuery.data?.locations ?? [];

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/catalog"
        backLabel="Catalog"
        title="Locations"
        subtitle="Storage spots in your kitchen. Frozen locations trigger freeze/thaw expiry rules when stock moves."
      />

      <Card title="Active locations" badge={<Badge>{locations.length}</Badge>} flush>
        {locationsQuery.isLoading ? (
          <div className={uiStyles.cardBody}>
            <p className={uiStyles.hint}>Loading locations…</p>
          </div>
        ) : locations.length === 0 ? (
          <div className={uiStyles.emptyState}>
            <p>No locations yet — add your first one below.</p>
          </div>
        ) : (
          <ul className={uiStyles.rowList}>
            {locations.map((loc) => (
              <li key={loc.id} className={uiStyles.rowItem}>
                <div className={uiStyles.rowMain}>
                  <span className={uiStyles.rowPrimary}>{loc.name}</span>
                  <span className={uiStyles.rowSecondary}>{loc.type}</span>
                </div>
                <div className={uiStyles.rowTrailing}>
                  <Badge tone={loc.type === 'Frozen' ? 'info' : 'neutral'}>{loc.type}</Badge>
                  <button
                    type="button"
                    className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                    disabled={archiveMutation.isPending}
                    onClick={() => archiveMutation.mutate(loc.id)}
                  >
                    Remove
                  </button>
                </div>
              </li>
            ))}
          </ul>
        )}
      </Card>

      <Card title="Add location">
        <form onSubmit={handleSubmit} className={uiStyles.cardBody} style={{ padding: 0 }}>
          {formError && (
            <div className={uiStyles.errorBanner} role="alert">
              {formError}
            </div>
          )}
          <div className={uiStyles.inlineForm}>
            <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`}>
              <label className={uiStyles.label} htmlFor="loc-name">
                Name
              </label>
              <input
                id="loc-name"
                className={uiStyles.input}
                maxLength={100}
                required
                placeholder="e.g. Chest Freezer"
                value={name}
                onChange={(e) => setName(e.target.value)}
              />
            </div>
            <div className={uiStyles.field} style={{ width: 160 }}>
              <label className={uiStyles.label} htmlFor="loc-type">
                Type
              </label>
              <select
                id="loc-type"
                className={uiStyles.select}
                value={type}
                onChange={(e) => setType(e.target.value as 'Ambient' | 'Frozen')}
              >
                <option value="Ambient">Ambient</option>
                <option value="Frozen">Frozen</option>
              </select>
            </div>
            <button
              type="submit"
              className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
              disabled={createMutation.isPending}
            >
              {createMutation.isPending ? 'Adding…' : 'Add location'}
            </button>
          </div>
        </form>
      </Card>
    </div>
  );
}
