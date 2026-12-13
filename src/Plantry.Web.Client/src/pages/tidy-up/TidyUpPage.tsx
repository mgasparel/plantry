import { Link } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { tidyUpApi, type TidyUpPageResponse } from '../../api/slice2';
import { ApiError } from '../../api/client';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';

function resolveFixLink(fixUrl: string): { isSpa: boolean; to: string } {
  const catalogMatch = /^\/Catalog\/Products\/([^#?]+)(#.*)?$/i.exec(fixUrl);
  if (catalogMatch) {
    return {
      isSpa: true,
      to: `/catalog/products/${catalogMatch[1]}${catalogMatch[2] ?? ''}`,
    };
  }
  const pantryMatch = /^\/Pantry\/Products\/Detail\/([^#?]+)(#.*)?$/i.exec(fixUrl);
  if (pantryMatch) {
    return {
      isSpa: true,
      to: `/pantry/products/${pantryMatch[1]}${pantryMatch[2] ?? ''}`,
    };
  }
  return { isSpa: false, to: fixUrl };
}

export function TidyUpPage() {
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const query = useQuery({
    queryKey: ['tidy-up'],
    queryFn: () => tidyUpApi.get(),
  });

  const syncAfterMutation = (updated: TidyUpPageResponse) => {
    queryClient.setQueryData(['tidy-up'], updated);
    queryClient.setQueryData(['shell', 'nav-status'], {
      tidyUpCount: updated.openCount,
    });
  };

  const dismissMutation = useMutation({
    mutationFn: ({
      detectorId,
      subjectId,
      factsFingerprint,
    }: {
      detectorId: string;
      subjectId: string;
      factsFingerprint: string;
    }) => tidyUpApi.dismiss(detectorId, subjectId, factsFingerprint),
    onSuccess: (updated) => {
      syncAfterMutation(updated);
      showToast('Finding dismissed.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not dismiss finding.', 'error');
    },
  });

  const restoreMutation = useMutation({
    mutationFn: ({ detectorId, subjectId }: { detectorId: string; subjectId: string }) =>
      tidyUpApi.restore(detectorId, subjectId),
    onSuccess: (updated) => {
      syncAfterMutation(updated);
      showToast('Finding restored.');
    },
    onError: (err) => {
      showToast(err instanceof ApiError ? err.message : 'Could not restore finding.', 'error');
    },
  });

  const data = query.data;
  const openCount = Number(data?.openCount ?? 0);

  return (
    <div className={uiStyles.page}>
      <PageHeader
        title="Tidy Up"
        subtitle="Small data issues across your pantry, catalog, and recipes that can affect planning or cooking."
        actions={
          data ? (
            <Badge tone={openCount > 0 ? 'warning' : 'success'}>
              {openCount > 0 ? `${openCount} open` : 'All tidy'}
            </Badge>
          ) : null
        }
      />

      {query.isLoading && (
        <Card>
          <p className={uiStyles.hint}>Checking your household…</p>
        </Card>
      )}

      {query.isError && (
        <div className={uiStyles.errorBanner} role="alert">
          Could not load Tidy Up findings.
        </div>
      )}

      {data && data.isAllTidy && (
        <Card>
          <div className={uiStyles.emptyState}>
            <h2 className={uiStyles.emptyTitle}>All tidy</h2>
            <p>
              Nothing needs your attention. Plantry re-checks as you cook, shop, and scan — anything
              new shows up here.
            </p>
          </div>
        </Card>
      )}

      {data &&
        data.groups.map((group) => {
          const isBehaviorAffecting = group.severity === 'BehaviorAffecting';
          return (
            <Card
              key={group.detectorId}
              title={group.title}
              subtitle={group.consequence}
              badge={
                <Badge tone={isBehaviorAffecting ? 'warning' : 'info'}>
                  {isBehaviorAffecting ? 'Affects planning' : 'Advisory'} · {group.rows.length}
                </Badge>
              }
              flush
            >
              <ul className={uiStyles.rowList}>
                {group.rows.map((row) => {
                  const link = resolveFixLink(row.fixUrl);
                  return (
                    <li
                      key={`${row.detectorId}-${row.subjectId}`}
                      className={uiStyles.rowItem}
                    >
                      <div className={uiStyles.rowMain}>
                        <div className={uiStyles.rowPrimary}>
                          <span>{row.subjectName}</span>
                          {row.specifics && (
                            <span className={uiStyles.hint}>— {row.specifics}</span>
                          )}
                        </div>
                        <span className={uiStyles.rowSecondary}>{row.consequence}</span>
                      </div>
                      <div className={uiStyles.rowTrailing}>
                        {link.isSpa ? (
                          <Link to={link.to} className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}>
                            {row.fixLabel} →
                          </Link>
                        ) : (
                          <a href={link.to} className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}>
                            {row.fixLabel} →
                          </a>
                        )}
                        <button
                          type="button"
                          className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                          disabled={dismissMutation.isPending}
                          onClick={() =>
                            dismissMutation.mutate({
                              detectorId: row.detectorId,
                              subjectId: row.subjectId,
                              factsFingerprint: row.factsFingerprint,
                            })
                          }
                        >
                          Dismiss
                        </button>
                      </div>
                    </li>
                  );
                })}
              </ul>
            </Card>
          );
        })}

      {data && data.dismissed.length > 0 && (
        <details className={uiStyles.disclosure}>
          <summary className={uiStyles.disclosureSummary}>
            <span>Dismissed ({data.dismissed.length})</span>
            <span className={uiStyles.hint}>Show / hide</span>
          </summary>
          <ul className={uiStyles.rowList}>
            {data.dismissed.map((item) => (
              <li
                key={`${item.finding.detectorId}-${item.finding.subjectId}`}
                className={uiStyles.rowItem}
              >
                <div className={uiStyles.rowMain}>
                  <div className={uiStyles.rowPrimary}>
                    <span>{item.finding.subjectName}</span>
                    {item.finding.specifics && (
                      <span className={uiStyles.hint}>— {item.finding.specifics}</span>
                    )}
                  </div>
                  <span className={uiStyles.rowSecondary}>
                    Dismissed {item.dismissedAgo} · reopens if its details change
                  </span>
                </div>
                <div className={uiStyles.rowTrailing}>
                  <button
                    type="button"
                    className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                    disabled={restoreMutation.isPending}
                    onClick={() =>
                      restoreMutation.mutate({
                        detectorId: item.finding.detectorId,
                        subjectId: item.finding.subjectId,
                      })
                    }
                  >
                    Restore
                  </button>
                </div>
              </li>
            ))}
          </ul>
        </details>
      )}
    </div>
  );
}
