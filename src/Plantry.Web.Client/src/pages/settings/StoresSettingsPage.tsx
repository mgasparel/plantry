import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { settingsApi, type StoreDirectoryMerchantDto } from '../../api/slice2';
import { ApiError } from '../../api/client';
import {
  Badge,
  Card,
  PageHeader,
  uiStyles,
  type BadgeTone,
} from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

export function StoresSettingsPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const [postalCode, setPostalCode] = useState('');
  const [nameQuery, setNameQuery] = useState('');
  const [searchedPostal, setSearchedPostal] = useState<string | null>(null);
  const [searchResults, setSearchResults] = useState<StoreDirectoryMerchantDto[]>([]);
  const [searchLoading, setSearchLoading] = useState(false);
  const [rowErrors, setRowErrors] = useState<Record<string, string>>({});

  const subsQuery = useQuery({
    queryKey: ['settings', 'stores', 'subscriptions'],
    queryFn: () => settingsApi.getStoreSubscriptions(),
  });

  const subscribeMutation = useMutation({
    mutationFn: ({
      externalRef,
      name,
      postal,
    }: {
      externalRef: string;
      name: string;
      postal: string;
    }) => settingsApi.subscribeStore(externalRef, name, postal),
    onSuccess: (updated, vars) => {
      queryClient.setQueryData(['settings', 'stores', 'subscriptions'], updated);
      setRowErrors((prev) => {
        const next = { ...prev };
        delete next[vars.externalRef];
        return next;
      });
      setSearchResults((prev) =>
        prev.map((m) => (m.externalRef === vars.externalRef ? { ...m, isSubscribed: true } : m)),
      );
      showToast(`Subscribed to ${vars.name}.`);
    },
    onError: (err, vars) => {
      setRowErrors((prev) => ({
        ...prev,
        [vars.externalRef]: err instanceof ApiError ? err.message : 'Could not subscribe.',
      }));
    },
  });

  const patchMutation = useMutation({
    mutationFn: ({ id, action }: { id: string; action: 'pause' | 'resume' }) =>
      settingsApi.patchStoreSubscription(id, action),
    onSuccess: (updated, vars) => {
      queryClient.setQueryData(['settings', 'stores', 'subscriptions'], updated);
      showToast(vars.action === 'pause' ? 'Store paused.' : 'Store resumed.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Action failed.', 'error');
    },
  });

  const unsubscribeMutation = useMutation({
    mutationFn: (id: string) => settingsApi.unsubscribeStore(id),
    onSuccess: (updated) => {
      queryClient.setQueryData(['settings', 'stores', 'subscriptions'], updated);
      showToast('Unsubscribed from store.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not unsubscribe.', 'error');
    },
  });

  const handleSearch = async (e: FormEvent) => {
    e.preventDefault();
    setSearchLoading(true);
    setRowErrors({});
    try {
      const res = await settingsApi.searchStores(postalCode.trim(), nameQuery.trim() || undefined);
      setSearchedPostal(res.postalCode);
      setSearchResults(res.results);
    } catch (err) {
      showToast(err instanceof ApiError ? err.message : 'Store search failed.', 'error');
    } finally {
      setSearchLoading(false);
    }
  };

  const subscriptions = subsQuery.data?.subscriptions ?? [];
  const activeSubs = subscriptions.filter((s) => s.isActive);
  const pausedSubs = subscriptions.filter((s) => !s.isActive);

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/settings"
        backLabel="Settings"
        title="Stores & deals"
        subtitle="Choose which local grocery flyers Plantry pulls weekly deals from."
      />

      <Card title="Your stores" badge={<Badge>{activeSubs.length} active</Badge>} flush>
        {subsQuery.isLoading ? (
          <div className={uiStyles.cardBody}>
            <p className={uiStyles.hint}>Loading subscriptions…</p>
          </div>
        ) : subscriptions.length === 0 ? (
          <div className={uiStyles.emptyState}>
            <p>No store subscriptions yet. Search by postal code below to add one.</p>
          </div>
        ) : (
          <>
            {activeSubs.length > 0 && (
              <ul className={uiStyles.rowList}>
                {activeSubs.map((sub) => (
                  <li key={sub.id} className={uiStyles.rowItem}>
                    <div className={uiStyles.rowMain}>
                      <div className={uiStyles.rowPrimary}>
                        <span>{sub.storeName}</span>
                        <Badge tone={sub.statusTone as BadgeTone}>{sub.statusLabel}</Badge>
                      </div>
                      <span className={uiStyles.rowSecondary}>{sub.postalCode}</span>
                    </div>
                    <div className={uiStyles.rowTrailing}>
                      <button
                        type="button"
                        className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                        disabled={patchMutation.isPending}
                        onClick={() => patchMutation.mutate({ id: sub.id, action: 'pause' })}
                      >
                        Pause
                      </button>
                      <button
                        type="button"
                        className={`${uiStyles.btn} ${uiStyles.btnDanger} ${uiStyles.btnSm}`}
                        disabled={unsubscribeMutation.isPending}
                        onClick={() => unsubscribeMutation.mutate(sub.id)}
                      >
                        Unsubscribe
                      </button>
                    </div>
                  </li>
                ))}
              </ul>
            )}

            {pausedSubs.length > 0 && (
              <div className={uiStyles.cardFooter}>
                <p className={uiStyles.eyebrow} style={{ marginBottom: 8 }}>
                  Paused
                </p>
                <ul className={uiStyles.rowList}>
                  {pausedSubs.map((sub) => (
                    <li key={sub.id} className={uiStyles.rowItem} style={{ paddingInline: 0 }}>
                      <div className={uiStyles.rowMain}>
                        <div className={uiStyles.rowPrimary}>
                          <span>{sub.storeName}</span>
                          <Badge tone="neutral">Paused</Badge>
                        </div>
                        <span className={uiStyles.rowSecondary}>{sub.postalCode}</span>
                      </div>
                      <button
                        type="button"
                        className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                        disabled={patchMutation.isPending}
                        onClick={() => patchMutation.mutate({ id: sub.id, action: 'resume' })}
                      >
                        Resume
                      </button>
                    </li>
                  ))}
                </ul>
              </div>
            )}
          </>
        )}
      </Card>

      <Card
        title="Add a store"
        subtitle="New subscriptions show 'Not pulled yet' until the next daily flyer pull."
      >
        <form onSubmit={(e) => void handleSearch(e)} className={uiStyles.inlineForm}>
          <div className={uiStyles.field} style={{ width: 220 }}>
            <label className={uiStyles.label} htmlFor="store-postal">
              Postal code
            </label>
            <input
              id="store-postal"
              className={uiStyles.input}
              placeholder="e.g. K1A 0B1"
              value={postalCode}
              onChange={(e) => setPostalCode(e.target.value)}
            />
          </div>
          <div className={`${uiStyles.field} ${uiStyles.fieldGrow}`}>
            <label className={uiStyles.label} htmlFor="store-query">
              Store name (optional)
            </label>
            <input
              id="store-query"
              className={uiStyles.input}
              placeholder="Filter by store name"
              value={nameQuery}
              onChange={(e) => setNameQuery(e.target.value)}
            />
          </div>
          <button
            type="submit"
            className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
            disabled={searchLoading}
          >
            {searchLoading ? 'Searching…' : 'Search'}
          </button>
        </form>

        {searchedPostal === null ? (
          <p className={uiStyles.hint}>Enter a postal code to find nearby flyers.</p>
        ) : searchResults.length === 0 ? (
          <p className={uiStyles.hint}>No stores matched that search.</p>
        ) : (
          <ul className={uiStyles.rowList}>
            {searchResults.map((merchant) => (
              <li
                key={merchant.externalRef}
                className={uiStyles.rowItem}
                style={{ paddingInline: 0 }}
              >
                <div className={uiStyles.rowMain}>
                  <span className={uiStyles.rowPrimary}>{merchant.name}</span>
                  <span className={uiStyles.rowSecondary}>{merchant.postalCode}</span>
                  {rowErrors[merchant.externalRef] && (
                    <span className={uiStyles.fieldError}>{rowErrors[merchant.externalRef]}</span>
                  )}
                </div>
                {merchant.isSubscribed ? (
                  <Badge tone="success">Subscribed</Badge>
                ) : (
                  <button
                    type="button"
                    className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                    disabled={subscribeMutation.isPending}
                    onClick={() =>
                      subscribeMutation.mutate({
                        externalRef: merchant.externalRef,
                        name: merchant.name,
                        postal: merchant.postalCode,
                      })
                    }
                  >
                    Subscribe
                  </button>
                )}
              </li>
            ))}
          </ul>
        )}
      </Card>
    </div>
  );
}
