import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/client';
import {
  dealsApi,
  type DealReviewItemDto,
  type DealReviewResponse,
} from '../../api/slice4';
import { Badge, Card, PageHeader, uiStyles } from '../../components/ui/Primitives';
import { useToast } from '../../components/ui/ToastContext';
import {
  CorrectDealSheet,
  DealReviewCard,
  Step2SwipeDeck,
  UnitMismatchHint,
} from './DealReviewComponents';
import styles from './DealsPage.module.css';

export function DealReviewPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { showToast } = useToast();

  const flyerParam = searchParams.get('flyer');
  const stepRaw = searchParams.get('step');
  const stepParam = stepRaw ? Number(stepRaw) : null;
  const dealIdParam = searchParams.get('dealId');

  const [uncheckedMap, setUncheckedMap] = useState<Record<string, boolean>>({});
  const [step3Filter, setStep3Filter] = useState('');
  const [correctingDeal, setCorrectingDeal] = useState<DealReviewItemDto | null>(null);
  const [sheetError, setSheetError] = useState<string | null>(null);

  const reviewQuery = useQuery({
    queryKey: ['deals', 'review', flyerParam, stepParam, dealIdParam],
    queryFn: () =>
      dealsApi.getReview({
        flyer: flyerParam,
        step: stepParam && Number.isFinite(stepParam) ? stepParam : null,
        dealId: dealIdParam,
      }),
    retry: false,
  });

  useEffect(() => {
    if (reviewQuery.isError && dealIdParam) {
      showToast('That deal was not found or has already been rejected.');
      navigate('/deals/review', { replace: true });
    }
  }, [reviewQuery.isError, dealIdParam, navigate, showToast]);

  const data = reviewQuery.data;

  useEffect(() => {
    if (!data) return;
    const next: Record<string, boolean> = {};
    for (const id of data.uncheckedIds) next[id] = true;
    setUncheckedMap(next);
  }, [data]);

  async function applyQueueResult(nextQueue: DealReviewResponse, toast?: string | null, createdProduct?: boolean) {
    if (toast) showToast(toast);

    await Promise.all([
      queryClient.invalidateQueries({ queryKey: ['deals'] }),
      queryClient.invalidateQueries({ queryKey: ['shopping'] }),
      queryClient.invalidateQueries({ queryKey: ['today'] }),
      ...(createdProduct
        ? [
            queryClient.invalidateQueries({ queryKey: ['catalog'] }),
            queryClient.invalidateQueries({ queryKey: ['pantry'] }),
          ]
        : []),
    ]);

    if (dealIdParam) {
      navigate('/deals', { replace: true });
      return;
    }

    if (!nextQueue.showHandoff && nextQueue.activeFlyerKey) {
      const nextParams = new URLSearchParams();
      nextParams.set('flyer', nextQueue.activeFlyerKey);
      nextParams.set('step', String(Number(nextQueue.activeStep)));
      setSearchParams(nextParams, { replace: true });
      queryClient.setQueryData(['deals', 'review', nextQueue.activeFlyerKey, Number(nextQueue.activeStep), null], nextQueue);
    } else {
      queryClient.setQueryData(['deals', 'review', flyerParam, stepParam, null], nextQueue);
    }
  }

  const step1CheckMutation = useMutation({
    mutationFn: ({ dealId, isChecked }: { dealId: string; isChecked: boolean }) =>
      dealsApi.setStep1Check(dealId, isChecked),
  });

  const confirmMutation = useMutation({
    mutationFn: (deal: DealReviewItemDto) =>
      dealsApi.confirm(deal.dealId, {
        flyer: data?.activeFlyerKey ?? flyerParam,
        step: data ? Number(data.activeStep) : stepParam,
      }),
    onSuccess: (res) => applyQueueResult(res.queue, res.toast),
    onError: (err) => {
      showToast(err instanceof ApiError ? err.detail ?? err.message : "Couldn't confirm that deal.");
    },
  });

  const rejectMutation = useMutation({
    mutationFn: (deal: DealReviewItemDto) =>
      dealsApi.reject(deal.dealId, {
        flyer: data?.activeFlyerKey ?? flyerParam,
        step: data ? Number(data.activeStep) : stepParam,
      }),
    onSuccess: (res) => applyQueueResult(res.queue, res.toast),
    onError: (err) => {
      showToast(err instanceof ApiError ? err.detail ?? err.message : "Couldn't dismiss that deal.");
    },
  });

  const correctMutation = useMutation({
    mutationFn: ({
      dealId,
      payload,
    }: {
      dealId: string;
      createdProduct?: boolean;
      payload: Parameters<typeof dealsApi.correct>[1];
    }) => dealsApi.correct(dealId, payload),
    onSuccess: async (res, vars) => {
      setCorrectingDeal(null);
      setSheetError(null);
      await applyQueueResult(res.queue, res.toast, vars.createdProduct);
    },
    onError: (err) => {
      setSheetError(err instanceof ApiError ? err.detail ?? err.message : "Couldn't save that correction.");
    },
  });

  const confirmAllMutation = useMutation({
    mutationFn: ({ dealIds, checklistCommit }: { dealIds: string[]; checklistCommit: boolean }) =>
      dealsApi.confirmAll({
        flyer: data?.activeFlyerKey ?? flyerParam ?? '',
        step: data ? Number(data.activeStep) : stepParam,
        dealIds,
        checklistCommit,
      }),
    onSuccess: (res) => applyQueueResult(res.queue, res.toast),
  });

  const dismissAllMutation = useMutation({
    mutationFn: (dealIds?: string[]) =>
      dealsApi.dismissAll({
        flyer: data?.activeFlyerKey ?? flyerParam ?? '',
        step: data ? Number(data.activeStep) : stepParam,
        dealIds: dealIds ?? null,
      }),
    onSuccess: (res) => {
      setStep3Filter('');
      return applyQueueResult(res.queue, res.toast);
    },
  });

  const anyMutating =
    confirmMutation.isPending ||
    rejectMutation.isPending ||
    correctMutation.isPending ||
    confirmAllMutation.isPending ||
    dismissAllMutation.isPending;

  function selectFlyer(key: string) {
    setStep3Filter('');
    const next = new URLSearchParams();
    next.set('flyer', key);
    setSearchParams(next);
  }

  function selectStep(step: number) {
    if (!data?.activeFlyerKey) return;
    const next = new URLSearchParams();
    next.set('flyer', data.activeFlyerKey);
    next.set('step', String(step));
    setSearchParams(next);
  }

  function toggleStep1Check(dealId: string) {
    const currentlyChecked = !uncheckedMap[dealId];
    const nextChecked = !currentlyChecked;
    setUncheckedMap((prev) => {
      const copy = { ...prev };
      if (nextChecked) delete copy[dealId];
      else copy[dealId] = true;
      return copy;
    });
    step1CheckMutation.mutate({ dealId, isChecked: nextChecked });
  }

  const step1CheckedIds = useMemo(() => {
    if (!data) return [];
    return data.step1Deals.filter((d) => !uncheckedMap[d.dealId]).map((d) => d.dealId);
  }, [data, uncheckedMap]);

  const filteredStep3Deals = useMemo(() => {
    if (!data) return [];
    const needle = step3Filter.trim().toLowerCase();
    if (!needle) return data.step3Deals;
    return data.step3Deals.filter(
      (d) =>
        d.displayName.toLowerCase().includes(needle) ||
        d.rawName.toLowerCase().includes(needle) ||
        (d.brand ?? '').toLowerCase().includes(needle),
    );
  }, [data, step3Filter]);

  const activeStep = data ? Number(data.activeStep) : 1;
  const activeChapter = data?.rail.chapters.find((c) => c.isActive) ?? null;

  const nextWorkStep = useMemo(() => {
    if (!data) return null;
    const counts = [
      { step: 1, count: data.step1Deals.length },
      { step: 2, count: data.step2Deals.length },
      { step: 3, count: data.step3Deals.length },
    ];
    return counts.find((c) => c.step !== activeStep && c.count > 0)?.step ?? null;
  }, [data, activeStep]);

  return (
    <div className={uiStyles.page}>
      <PageHeader
        backTo="/deals"
        backLabel="Deals"
        title={data?.isSingleCorrection ? 'Correct deal match' : 'Review deals'}
        subtitle={
          data?.isSingleCorrection
            ? 'Re-match or reject this flyer deal.'
            : 'Work one weekly flyer at a time: confirm sure matches, judge close calls, and clear clutter.'
        }
      />

      {reviewQuery.isError && !dealIdParam && (
        <div className={uiStyles.alertDanger} role="alert">
          Could not load the deal review queue.
        </div>
      )}

      {/* Single-deal correction mode */}
      {data && data.isSingleCorrection && data.singleDeal && (
        <Card title="Selected deal" flush>
          <ul className={uiStyles.rowList}>
            <DealReviewCard
              item={data.singleDeal}
              busy={anyMutating}
              onConfirm={(d) => confirmMutation.mutate(d)}
              onCorrect={(d) => {
                setSheetError(null);
                setCorrectingDeal(d);
              }}
              onReject={(d) => rejectMutation.mutate(d)}
            />
          </ul>
        </Card>
      )}

      {/* Queue mode */}
      {data && !data.isSingleCorrection && (
        <>
          {Number(data.totalCount) > 0 && (
            <div className={styles.progressBarWrap}>
              <div className={styles.progressHeader}>
                <span>
                  {Number(data.reviewedCount)} of {Number(data.totalCount)} reviewed
                </span>
                <span>{Number(data.overallPercent)}%</span>
              </div>
              <div className={styles.meterTrack}>
                <div className={styles.meterFill} style={{ width: `${Number(data.overallPercent)}%` }} />
              </div>
            </div>
          )}

          {/* Flyer Rail */}
          {data.rail.chapters.length > 0 && (
            <div>
              {!data.rail.isCompact ? (
                <div className={styles.flyerChips}>
                  {data.rail.chapters.map((ch) => (
                    <div
                      key={ch.key}
                      role={ch.isDone ? undefined : 'button'}
                      tabIndex={ch.isDone ? undefined : 0}
                      className={`${styles.flyerChip} ${ch.isActive ? styles.flyerChipActive : ''} ${
                        ch.isDone ? styles.flyerChipDone : ''
                      }`}
                      onClick={() => {
                        if (!ch.isDone) selectFlyer(ch.key);
                      }}
                      onKeyDown={(e) => {
                        if (!ch.isDone && (e.key === 'Enter' || e.key === ' ')) {
                          e.preventDefault();
                          selectFlyer(ch.key);
                        }
                      }}
                    >
                      <div className={styles.flyerChipTop}>
                        <span className={styles.flyerStore}>{ch.storeName}</span>
                        {ch.isDone ? (
                          <Badge tone="success">✓ done</Badge>
                        ) : (
                          <Badge tone={ch.isUrgent ? 'warning' : 'neutral'}>{ch.pendingExpiryLabel}</Badge>
                        )}
                      </div>
                      <div className={styles.flyerMeta}>
                        <span>Valid {ch.validRange}</span>
                        {ch.flyerUrl && (
                          <a
                            href={ch.flyerUrl}
                            target="_blank"
                            rel="noopener noreferrer"
                            onClick={(e) => e.stopPropagation()}
                          >
                            View flyer ↗
                          </a>
                        )}
                      </div>
                    </div>
                  ))}
                </div>
              ) : (
                <div>
                  {Number(data.rail.waitingCount) > 0 && (
                    <p className={styles.compactRailSummary}>
                      {Number(data.rail.waitingCount)} flyers waiting · {Number(data.rail.waitingDeals)} deals · closest
                      expiry {data.rail.soonestExpiryLabel}
                    </p>
                  )}
                  <div className={styles.flyerPills}>
                    {data.rail.chapters.map((ch) => (
                      <button
                        key={ch.key}
                        type="button"
                        disabled={ch.isDone}
                        className={`${styles.flyerPill} ${ch.isActive ? styles.flyerPillActive : ''}`}
                        onClick={() => selectFlyer(ch.key)}
                      >
                        <span>{ch.storeName}</span>
                        {ch.isDone ? <span>✓</span> : <span>{ch.expiryShort}</span>}
                      </button>
                    ))}
                  </div>
                  {activeChapter && (
                    <div className={styles.activeFlyerLine}>
                      <span>
                        <strong>{activeChapter.storeName}</strong> · Valid {activeChapter.validRange}
                      </span>
                      {activeChapter.flyerUrl && (
                        <a href={activeChapter.flyerUrl} target="_blank" rel="noopener noreferrer">
                          View flyer ↗
                        </a>
                      )}
                    </div>
                  )}
                </div>
              )}
            </div>
          )}

          {/* All caught up */}
          {!data.activeFlyerKey && (
            <Card>
              <div className={uiStyles.emptyState}>
                <p className={uiStyles.emptyStateTitle}>All caught up</p>
                <p className={uiStyles.emptyStateDesc}>
                  Every pending flyer deal has been reviewed. Active matched deals are live on your Deals page.
                </p>
                <Link to="/deals" className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}>
                  Back to deals
                </Link>
              </div>
            </Card>
          )}

          {/* Per-flyer handoff interstitial */}
          {data.activeFlyerKey && data.showHandoff && (
            <Card>
              <div className={uiStyles.emptyState}>
                <p className={uiStyles.emptyStateTitle}>Flyer cleared</p>
                <p className={uiStyles.emptyStateDesc}>
                  Next up: <strong>{data.activeFlyerStoreName}</strong> ({Number(data.activeFlyerPendingCount)}{' '}
                  {Number(data.activeFlyerPendingCount) === 1 ? 'deal' : 'deals'} · expires in{' '}
                  {Number(data.activeFlyerExpiresInDays)}d).
                </p>
                <button
                  type="button"
                  className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
                  onClick={() => selectFlyer(data.activeFlyerKey!)}
                >
                  Review {data.activeFlyerStoreName}
                </button>
              </div>
            </Card>
          )}

          {/* Active flyer 3-step guided review */}
          {data.activeFlyerKey && !data.showHandoff && (
            <>
              <nav className={styles.stepperNav} aria-label="Review steps">
                <button
                  type="button"
                  className={`${styles.stepBtn} ${activeStep === 1 ? styles.stepBtnActive : ''}`}
                  aria-current={activeStep === 1 ? 'step' : undefined}
                  onClick={() => selectStep(1)}
                >
                  <span>1 Confirm the sure things</span>
                  <Badge tone={data.step1Deals.length === 0 ? 'success' : 'neutral'}>
                    {data.step1Deals.length === 0 ? '✓' : data.step1Deals.length}
                  </Badge>
                </button>
                <button
                  type="button"
                  className={`${styles.stepBtn} ${activeStep === 2 ? styles.stepBtnActive : ''}`}
                  aria-current={activeStep === 2 ? 'step' : undefined}
                  onClick={() => selectStep(2)}
                >
                  <span>2 Judgement calls</span>
                  <Badge tone={data.step2Deals.length === 0 ? 'success' : 'neutral'}>
                    {data.step2Deals.length === 0 ? '✓' : data.step2Deals.length}
                  </Badge>
                </button>
                <button
                  type="button"
                  className={`${styles.stepBtn} ${activeStep === 3 ? styles.stepBtnActive : ''}`}
                  aria-current={activeStep === 3 ? 'step' : undefined}
                  onClick={() => selectStep(3)}
                >
                  <span>3 Everything else</span>
                  <Badge tone={data.step3Deals.length === 0 ? 'success' : 'neutral'}>
                    {data.step3Deals.length === 0 ? '✓' : data.step3Deals.length}
                  </Badge>
                </button>
              </nav>

              {/* Step 1: Pre-checked checklist */}
              {activeStep === 1 && (
                <Card
                  title="Confirm the sure things"
                  subtitle="High-confidence matches are pre-checked for one-tap confirmation."
                  flush
                  footer={
                    data.step1Deals.length > 0 ? (
                      <div className={styles.checklistFooter}>
                        <span className={uiStyles.rowSecondary}>
                          Anything you uncheck joins the judgement calls in step 2 — nothing is lost.
                        </span>
                        <button
                          type="button"
                          className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}
                          disabled={anyMutating}
                          onClick={() =>
                            confirmAllMutation.mutate({
                              dealIds: step1CheckedIds,
                              checklistCommit: true,
                            })
                          }
                        >
                          ✓ Confirm {step1CheckedIds.length}{' '}
                          {step1CheckedIds.length === 1 ? 'match' : 'matches'}
                        </button>
                      </div>
                    ) : undefined
                  }
                >
                  {data.step1Deals.length === 0 ? (
                    <div className={uiStyles.cardBody}>
                      <div className={uiStyles.emptyState}>
                        <p className={uiStyles.emptyStateTitle}>✓ All sure matches handled</p>
                        {nextWorkStep && (
                          <button
                            type="button"
                            className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                            onClick={() => selectStep(nextWorkStep)}
                          >
                            Go to step {nextWorkStep} →
                          </button>
                        )}
                      </div>
                    </div>
                  ) : (
                    <div>
                      {data.step1Deals.map((deal) => {
                        const isChecked = !uncheckedMap[deal.dealId];
                        return (
                          <div
                            key={deal.dealId}
                            className={styles.checklistRow}
                            onClick={() => toggleStep1Check(deal.dealId)}
                          >
                            <div className={styles.checklistLeft}>
                              <input
                                type="checkbox"
                                checked={isChecked}
                                aria-label={`Confirm ${deal.displayName} as ${deal.suggestedProductName ?? 'match'}`}
                                onChange={() => toggleStep1Check(deal.dealId)}
                                onClick={(e) => e.stopPropagation()}
                              />
                              <div className={uiStyles.rowMain}>
                                <div className={uiStyles.rowPrimary}>
                                  <span title={deal.rawName}>{deal.displayName}</span>
                                  <span className={styles.priceMain}>{deal.formattedPrice}</span>
                                  {deal.priceBasis && <span className={styles.priceBasis}>{deal.priceBasis}</span>}
                                  <span>→</span>
                                  <strong>{deal.suggestedProductName}</strong>
                                  {deal.suggestedProductIsParent && <Badge>any variant</Badge>}
                                  <UnitMismatchHint hint={deal.unitMismatchHint} />
                                </div>
                                {deal.suggestedProductUnitCode && (
                                  <span className={uiStyles.rowSecondary}>
                                    Stocked as {deal.suggestedProductUnitCode}
                                  </span>
                                )}
                              </div>
                            </div>
                          </div>
                        );
                      })}
                    </div>
                  )}
                </Card>
              )}

              {/* Step 2: Judgement-call swipe deck */}
              {activeStep === 2 &&
                (data.step2Deals.length === 0 ? (
                  <Card>
                    <div className={uiStyles.emptyState}>
                      <p className={uiStyles.emptyStateTitle}>✓ All judgement calls handled</p>
                      {nextWorkStep && (
                        <button
                          type="button"
                          className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                          onClick={() => selectStep(nextWorkStep)}
                        >
                          Go to step {nextWorkStep} →
                        </button>
                      )}
                    </div>
                  </Card>
                ) : (
                  <Step2SwipeDeck
                    flyerKey={data.activeFlyerKey}
                    deals={data.step2Deals}
                    sheetOpen={Boolean(correctingDeal)}
                    busy={anyMutating}
                    onConfirm={(d) => confirmMutation.mutate(d)}
                    onCorrect={(d) => {
                      setSheetError(null);
                      setCorrectingDeal(d);
                    }}
                    onReject={(d) => rejectMutation.mutate(d)}
                  />
                ))}

              {/* Step 3: Browsable unmatched list */}
              {activeStep === 3 && (
                <Card
                  title="Everything else"
                  subtitle="Items not yet in your catalog — match the ones you care about or dismiss the rest."
                  headerActions={
                    data.step3Deals.length > 0 ? (
                      <div className={styles.step3Toolbar}>
                        <input
                          type="search"
                          className={uiStyles.input}
                          placeholder="Filter… (e.g. watermelon)"
                          aria-label="Filter unmatched deals"
                          value={step3Filter}
                          onChange={(e) => setStep3Filter(e.target.value)}
                        />
                        {(() => {
                          const isNarrowed =
                            step3Filter.trim().length > 0 && filteredStep3Deals.length < data.step3Deals.length;
                          const label = isNarrowed
                            ? `Dismiss these (${filteredStep3Deals.length})`
                            : `Dismiss all (${data.step3Deals.length})`;
                          return (
                            <button
                              type="button"
                              className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                              disabled={anyMutating || filteredStep3Deals.length === 0}
                              onClick={() =>
                                dismissAllMutation.mutate(
                                  isNarrowed ? filteredStep3Deals.map((d) => d.dealId) : undefined,
                                )
                              }
                            >
                              {label}
                            </button>
                          );
                        })()}
                      </div>
                    ) : undefined
                  }
                  flush
                >
                  {data.step3Deals.length === 0 ? (
                    <div className={uiStyles.cardBody}>
                      <div className={uiStyles.emptyState}>
                        <p className={uiStyles.emptyStateTitle}>✓ Everything else cleared</p>
                        {nextWorkStep && (
                          <button
                            type="button"
                            className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                            onClick={() => selectStep(nextWorkStep)}
                          >
                            Go to step {nextWorkStep} →
                          </button>
                        )}
                      </div>
                    </div>
                  ) : filteredStep3Deals.length === 0 ? (
                    <div className={uiStyles.cardBody}>
                      <div className={uiStyles.emptyState}>
                        <p className={uiStyles.emptyStateDesc}>
                          Nothing matches “{step3Filter.trim()}” — it may already be handled.
                        </p>
                      </div>
                    </div>
                  ) : (
                    <ul className={uiStyles.rowList}>
                      {filteredStep3Deals.map((deal) => (
                        <DealReviewCard
                          key={deal.dealId}
                          item={deal}
                          busy={anyMutating}
                          onConfirm={(d) => confirmMutation.mutate(d)}
                          onCorrect={(d) => {
                            setSheetError(null);
                            setCorrectingDeal(d);
                          }}
                          onReject={(d) => rejectMutation.mutate(d)}
                        />
                      ))}
                    </ul>
                  )}
                </Card>
              )}
            </>
          )}
        </>
      )}

      {data && (
        <CorrectDealSheet
          deal={correctingDeal}
          options={data}
          submitting={correctMutation.isPending}
          error={sheetError}
          onClose={() => {
            setCorrectingDeal(null);
            setSheetError(null);
          }}
          onSubmitExisting={(dealId, productId) =>
            correctMutation.mutate({
              dealId,
              payload: {
                productId,
                flyer: data.activeFlyerKey ?? flyerParam,
                step: Number(data.activeStep),
              },
            })
          }
          onSubmitNew={(dealId, newProd) =>
            correctMutation.mutate({
              dealId,
              createdProduct: true,
              payload: {
                newProductName: newProd.name,
                newProductUnitId: newProd.unitId,
                newProductCategoryId: newProd.categoryId,
                newProductDefaultLocationId: newProd.defaultLocationId,
                flyer: data.activeFlyerKey ?? flyerParam,
                step: Number(data.activeStep),
              },
            })
          }
        />
      )}
    </div>
  );
}
