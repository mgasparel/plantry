import { useState } from 'react';
import { Link } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { todayApi, type TodayMealSlotDto } from '../../api/slice3';
import {
  Badge,
  Card,
  PageHeader,
  uiStyles,
  type BadgeTone,
} from '../../components/ui/Primitives';
import styles from './TodayPage.module.css';

const AVATAR_HUES = [145, 35, 215, 10, 275, 175, 55, 320];

function expiryToneToBadge(tier: string): BadgeTone {
  if (tier === 'urgent') return 'danger';
  if (tier === 'soon') return 'warning';
  return 'success';
}

function MealSlotRow({ slot }: { slot: TodayMealSlotDto }) {
  if (!slot.isPlanned) {
    return (
      <div className={styles.mealCard}>
        <div className={styles.mealMain}>
          <span className={uiStyles.eyebrow}>{slot.slotLabel}</span>
          <span className={uiStyles.hint}>Nothing planned yet</span>
        </div>
        <a href="/MealPlan" className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}>
          Plan a meal
        </a>
      </div>
    );
  }

  const singleDish = slot.dishes.length === 1 ? slot.dishes[0] : null;
  const primaryTitle =
    slot.recipeName ??
    (slot.note ? slot.note : singleDish ? singleDish.name : slot.dishes.map((d) => d.name).join(' + '));

  const visibleAttendees = slot.effectiveAttendees.slice(0, 3);
  const extraAttendees = Math.max(0, slot.effectiveAttendees.length - 3);

  return (
    <div className={styles.mealCard}>
      {slot.hasPhoto && slot.photoUrl ? (
        <img src={slot.photoUrl} alt={primaryTitle} className={styles.mealThumb} />
      ) : (
        <div className={styles.mealThumb} aria-hidden="true">
          {slot.note ? '✎' : '🍲'}
        </div>
      )}

      <div className={styles.mealMain}>
        <div className={uiStyles.rowPrimary}>
          <span className={uiStyles.eyebrow}>{slot.slotLabel}</span>
          {slot.hasExpiringIngredients && <Badge tone="warning">Use soon</Badge>}
          {slot.isCooked && <Badge tone="success">Cooked</Badge>}
        </div>

        <div className={uiStyles.rowPrimary}>
          {slot.recipeId ? (
            <a href={`/Recipes/Details/${slot.recipeId}`}>{primaryTitle}</a>
          ) : (
            <span>{primaryTitle}</span>
          )}
        </div>

        {slot.dishes.length > 1 && (
          <span className={uiStyles.rowSecondary}>
            {slot.dishes.map((d) => `${d.name} (${d.formattedQuantity})`).join(' + ')}
          </span>
        )}

        <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 10 }}>
          {slot.cookTimeMinutes != null && (
            <span className={uiStyles.hint}>{slot.cookTimeMinutes} min</span>
          )}
          {singleDish && <span className={uiStyles.hint}>{singleDish.formattedQuantity}</span>}
          {visibleAttendees.length > 0 && (
            <span className={styles.avatarRow}>
              {visibleAttendees.map((a) => {
                const hue = AVATAR_HUES[Number(a.colorIndex) % AVATAR_HUES.length] ?? 145;
                return (
                  <span
                    key={a.userId}
                    title={a.displayName}
                    className={styles.avatar}
                    style={{
                      background: `oklch(0.88 0.06 ${hue})`,
                      color: `oklch(0.32 0.09 ${hue})`,
                    }}
                  >
                    {a.initials}
                  </span>
                );
              })}
              {extraAttendees > 0 && <span className={uiStyles.hint}>+{extraAttendees}</span>}
            </span>
          )}
        </div>

        <span className={uiStyles.hint}>
          {slot.isCooked
            ? 'Already cooked today'
            : slot.note
              ? 'Planned note'
              : slot.isFullyCookable
                ? "Everything's in your kitchen — ready to cook"
                : 'Ingredients to pick up first'}
        </span>
      </div>

      <div className={uiStyles.rowTrailing}>
        {slot.isCooked ? (
          <Badge tone="success">Done</Badge>
        ) : slot.recipeId ? (
          <a
            href={`/Recipes/${slot.recipeId}/Cook`}
            className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
          >
            Cook
          </a>
        ) : (
          <a
            href="/MealPlan"
            className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
          >
            View plan
          </a>
        )}
      </div>
    </div>
  );
}

export function TodayPage() {
  const [dismissedBanners, setDismissedBanners] = useState<string[]>([]);

  const query = useQuery({
    queryKey: ['today'],
    queryFn: () => todayApi.get(),
  });

  const data = query.data;
  const visibleBanners = (data?.pendingReviewBanners ?? []).filter(
    (b) => !dismissedBanners.includes(b.sessionId),
  );

  return (
    <div className={uiStyles.page} style={{ maxWidth: 1120 }}>
      <PageHeader
        title={data?.isColdStart ? 'Welcome to Plantry.' : data?.greeting ?? 'Today'}
        subtitle={
          data ? `${data.dateDisplay}${data.householdName ? ` · ${data.householdName}` : ''}` : undefined
        }
        actions={
          data && !data.isColdStart ? (
            <>
              <Link to="/pantry" className={`${uiStyles.btn} ${uiStyles.btnSecondary}`}>
                Pantry
              </Link>
              <a href="/MealPlan" className={`${uiStyles.btn} ${uiStyles.btnPrimary}`}>
                Weekly plan
              </a>
            </>
          ) : null
        }
      />

      {query.isLoading && (
        <Card>
          <p className={uiStyles.hint}>Loading your kitchen…</p>
        </Card>
      )}

      {query.isError && (
        <div className={uiStyles.errorBanner} role="alert">
          Could not load your Today dashboard.
        </div>
      )}

      {data && data.isColdStart && (
        <Card
          title="Get your kitchen set up"
          subtitle="Start anywhere — Plantry connects your pantry, recipes, and weekly plan as you go."
        >
          <div className={styles.heroSteps}>
            <Link to="/pantry/take-stock" className={uiStyles.hubCard}>
              <span className={uiStyles.eyebrow}>Step 1</span>
              <span className={uiStyles.hubCardTitle}>Stock your pantry</span>
              <span className={uiStyles.hubCardDesc}>
                Walk through your kitchen with Take Stock or add items directly in Pantry.
              </span>
            </Link>
            <a href="/Recipes" className={uiStyles.hubCard}>
              <span className={uiStyles.eyebrow}>Step 2</span>
              <span className={uiStyles.hubCardTitle}>Browse recipes</span>
              <span className={uiStyles.hubCardDesc}>
                Add your household favourites and see what you can cook with what you have.
              </span>
            </a>
            <a href="/MealPlan" className={uiStyles.hubCard}>
              <span className={uiStyles.eyebrow}>Step 3</span>
              <span className={uiStyles.hubCardTitle}>Plan your week</span>
              <span className={uiStyles.hubCardDesc}>
                Build a weekly plan and generate a shopping list for what&apos;s missing.
              </span>
            </a>
          </div>
        </Card>
      )}

      {data && !data.isColdStart && (
        <>
          {visibleBanners.length > 0 && (
            <div className={styles.bannerStack}>
              {visibleBanners.map((banner) => (
                <div
                  key={banner.sessionId}
                  className={`${styles.banner} ${banner.kind === 'deal' ? styles.bannerDeal : ''}`}
                >
                  <div className={uiStyles.rowMain}>
                    <span className={uiStyles.rowPrimary}>{banner.title}</span>
                    <span className={uiStyles.rowSecondary}>{banner.sub}</span>
                  </div>
                  <div className={uiStyles.rowTrailing}>
                    {banner.kind === 'deal' ? (
                      <Link
                        to="/deals/review"
                        className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                      >
                        Review
                      </Link>
                    ) : (
                      <a
                        href={banner.actionUrl}
                        className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                      >
                        Review
                      </a>
                    )}
                    <button
                      type="button"
                      className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                      aria-label={`Dismiss ${banner.title}`}
                      onClick={() => setDismissedBanners((prev) => [...prev, banner.sessionId])}
                    >
                      ×
                    </button>
                  </div>
                </div>
              ))}
            </div>
          )}

          <div className={styles.board}>
            {/* Left main: Today's meals */}
            <div className={styles.col}>
              <Card
                title="Today's meals"
                badge={
                  data.plannedMealsToday.length > 0 ? (
                    <Badge>
                      {data.plannedMealsToday.filter((s) => s.isPlanned).length}/
                      {data.plannedMealsToday.length} planned
                    </Badge>
                  ) : null
                }
                headerActions={
                  <a
                    href="/MealPlan"
                    className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                  >
                    Open weekly plan
                  </a>
                }
                flush
              >
                {data.plannedMealsToday.length === 0 ? (
                  <div className={uiStyles.emptyState}>
                    <p>No daily meal slots configured yet.</p>
                    <Link
                      to="/settings/meal-slots"
                      className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                    >
                      Set up meal slots
                    </Link>
                  </div>
                ) : (
                  <div>
                    {data.plannedMealsToday.map((slot) => (
                      <MealSlotRow key={slot.slotId} slot={slot} />
                    ))}
                  </div>
                )}
              </Card>

              {data.allMealsPlanned && (
                <Card>
                  <p className={uiStyles.rowPrimary}>Every meal&apos;s planned — nice.</p>
                </Card>
              )}
            </div>

            {/* Right rail */}
            <div className={styles.col}>
              {data.showTakeStockCta && (
                <Card
                  title="Stock your pantry"
                  subtitle="Your pantry is currently empty. Do a quick walk-through to populate your shelves."
                >
                  <div className={uiStyles.rowTrailing}>
                    <Link
                      to="/pantry/take-stock"
                      className={`${uiStyles.btn} ${uiStyles.btnPrimary} ${uiStyles.btnSm}`}
                    >
                      Take Stock
                    </Link>
                    <Link
                      to="/pantry"
                      className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                    >
                      Open Pantry
                    </Link>
                  </div>
                </Card>
              )}

              <Card
                title="Expiring soon"
                subtitle={`Next ${data.expiringSoonDays} days`}
                badge={
                  <Badge tone={data.expiringUrgent ? 'danger' : data.expiringSoon.length > 0 ? 'warning' : 'success'}>
                    {data.expiringSoon.length}
                  </Badge>
                }
                flush
                footer={
                  <div className={uiStyles.rowTrailing} style={{ justifyContent: 'space-between' }}>
                    <a
                      href="/Recipes?soon=true"
                      className={`${uiStyles.btn} ${uiStyles.btnSecondary} ${uiStyles.btnSm}`}
                    >
                      Use these up
                    </a>
                    <Link
                      to="/pantry"
                      className={`${uiStyles.btn} ${uiStyles.btnGhost} ${uiStyles.btnSm}`}
                    >
                      Review all in pantry →
                    </Link>
                  </div>
                }
              >
                {data.expiringSoon.length === 0 ? (
                  <div className={uiStyles.cardBody}>
                    <p className={uiStyles.hint}>
                      Nothing expiring in the next {data.expiringSoonDays} days.
                    </p>
                  </div>
                ) : (
                  <div>
                    {data.expiringSoon.map((item) => (
                      <Link
                        key={item.productId}
                        to={`/pantry/products/${item.productId}`}
                        className={styles.expLink}
                      >
                        <div className={uiStyles.rowMain}>
                          <span className={uiStyles.rowPrimary}>{item.name}</span>
                          <span className={uiStyles.rowSecondary}>
                            {parseFloat(Number(item.totalQuantity).toFixed(3))}{' '}
                            {item.displayUnitCode}
                            {item.locationDisplay ? ` · ${item.locationDisplay}` : ''}
                          </span>
                        </div>
                        <Badge tone={expiryToneToBadge(item.expiryTier)}>
                          {item.expiryLabel}
                        </Badge>
                      </Link>
                    ))}
                  </div>
                )}
              </Card>

              {data.stats && (
                <Card title="Did you know?">
                  <p className={uiStyles.pageSubtitle}>{data.stats.rotatingFactText}</p>
                  {data.stats.streakChips.length > 0 && (
                    <div className={styles.chipRow}>
                      {data.stats.streakChips.map((chip, idx) => (
                        <span key={idx} className={styles.statChip}>
                          <span aria-hidden="true">{chip.icon}</span>
                          <strong>{chip.value}</strong>
                          <span>{chip.label}</span>
                        </span>
                      ))}
                    </div>
                  )}
                </Card>
              )}
            </div>
          </div>
        </>
      )}
    </div>
  );
}
