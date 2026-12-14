import { Link } from 'react-router-dom';
import type { Commit, EditTarget, Schema, Week } from '../../api/slice8';
import { useState } from 'react';
import { WeekCalendar } from './WeekCalendar';
import { Icon, Avatar, money, Pantry } from './PlannerUI';
import css from './MealPlan.module.css';

export type Panel =
  | { type: 'edit'; target: EditTarget }
  | { type: 'move'; mealId: string }
  | { type: 'eat'; mealId: string; dishId: string }
  | { type: 'tune' };
interface Props {
  week: Week;
  commit: Commit;
  open: (panel: Panel) => void;
}

const dragType = 'application/x-plantry-meal';

export function WeekGrid(props: Props) {
  const { week, commit } = props;
  if (!week.slots.length) return <Link to="/settings/meal-slots">Add meal slots</Link>;
  const cells = new Map(week.cells.map((cell) => [cell.date + '/' + cell.slotId, cell]));
  return (
    <WeekCalendar days={week.days}>
      {(toggle) => (
        <div className={css.grid}>
          <div className={css.days}>
            {week.days.map((day) => (
              <div className={css.dayHead} key={day.dateIso}>
                <time dateTime={day.dateIso} aria-current={day.isToday ? 'date' : undefined}>
                  {toggle ? (
                    <button
                      aria-label={'Jump to day from ' + day.dayName}
                      className={css.dayJump}
                      onClick={toggle}
                    >
                      <span className={css.dhDow}>{day.dayName}</span>{' '}
                      <span className={css.dhDate}>{day.dateLabel}</span>
                    </button>
                  ) : (
                    <>
                      <span className={css.dhDow}>{day.dayName}</span>{' '}
                      <span className={css.dhDate}>{day.dateLabel}</span>
                    </>
                  )}
                </time>
                <button
                  className={css.dhAuto}
                  aria-label={'Auto-fill ' + day.dayName}
                  title={'Auto-fill ' + day.dayName}
                  onClick={() => commit((p) => p.generate(day.dateIso))}
                >
                  <Icon name="spark" />
                </button>
              </div>
            ))}
          </div>
          {week.slots.map((slot) => (
            <section className={css.slot} key={slot.id} aria-label={slot.label}>
              <div className={css.slotBand}>
                <div className={css.caption}>
                  <h2 className={css.sbName}>{slot.label}</h2>
                  <span className={css.sbAtt}>
                    <Avatars week={week} ids={slot.defaultAttendees} />
                  </span>
                  <span className={css.sbRule} />
                  <Link
                    className={css.sbManage}
                    aria-label="Manage slots"
                    to="/settings/meal-slots"
                    title="Manage meal slots"
                  >
                    <Icon name="settings" />
                  </Link>
                  <Link
                    className={css.sbManage}
                    aria-label="Dietary preferences"
                    to="/settings/preferences"
                    title="Dietary preferences"
                  >
                    <Icon name="person" />
                  </Link>
                </div>
              </div>
              {week.days.map((day) => (
                <MealCell
                  key={day.dateIso}
                  {...props}
                  slotLabel={slot.label}
                  cell={cells.get(day.dateIso + '/' + slot.id)!}
                />
              ))}
            </section>
          ))}
        </div>
      )}
    </WeekCalendar>
  );
}

function Avatars({ week, ids, limit = Infinity }: { week: Week; ids: string[]; limit?: number }) {
  const members = week.members.filter((m) => ids.includes(m.userId));
  return (
    <>
      {members.slice(0, limit).map((m) => (
        <Avatar key={m.userId} member={m} index={week.members.indexOf(m)} />
      ))}
      {members.length > limit && (
        <span
          className={css.plAv}
          title={members
            .slice(limit)
            .map((m) => m.displayName)
            .join(', ')}
        >
          +{members.length - limit}
        </span>
      )}
      {!members.length && <span className={css.srOnly}>No attendees</span>}
    </>
  );
}

function MealCell({
  cell,
  slotLabel,
  ...props
}: Props & { cell: Schema['PlannerWeekCell']; slotLabel: string }) {
  const { week, commit, open } = props;
  const { date, slotId, proposal, meals } = cell;
  const target = { date, slotId };
  const conflict = cell.hardConflict || cell.unfulfillable;
  const edit = () => open({ type: 'edit', target });
  const [drag, setDrag] = useState(false);
  return (
    <section
      className={[
        css.mcell,
        meals.length ? css.filled : proposal ? css.ghost : conflict ? css.conflict : css.empty,
        drag ? css.dragOver : '',
      ].join(' ')}
      aria-label={slotLabel + ' ' + date}
      onDragOver={(e) => {
        if (e.dataTransfer.types.includes(dragType)) {
          e.preventDefault();
          setDrag(true);
        }
      }}
      onDragLeave={() => setDrag(false)}
      onDrop={(e) => {
        setDrag(false);
        const id = e.dataTransfer.getData(dragType);
        if (id && !meals.some((m) => m.mealId === id)) {
          e.preventDefault();
          commit((p) => p.move(id, target));
        }
      }}
    >
      {meals.map((meal) => (
        <MealCard key={meal.mealId} meal={meal} {...props} target={target} />
      ))}
      {conflict && (
        <div className={css.conflictNotice} role="status">
          <Icon name="warn" />
          <div>
            {cell.hardConflict ? (
              <p>
                Attendees’ requirements conflict — no single dish works for everyone.{' '}
                <Link to="/settings/meal-slots">Adjust who’s attending</Link>
              </p>
            ) : (
              <p>
                Your recipe book has no{' '}
                {cell.missingTag
                  ? cell.missingTag + ' recipes'
                  : 'recipes matching this dietary requirement'}
                .{' '}
                <Link to="/recipes/new">
                  {cell.missingTag ? 'Add a ' + cell.missingTag + ' recipe' : 'Add a recipe'}
                </Link>
              </p>
            )}
          </div>
        </div>
      )}
      {proposal ? (
        <>
          <div className={css.ghTag}>
            <Icon name="spark" />
            Suggested
          </div>
          <div className={css.ghDishes}>
            {proposal.dishes.map((dish, i) => (
              <div key={i} className={css.ghDish}>
                {i > 0 && <span className={css.mdPlus}>+</span>}
                <Link
                  className={css.mdName}
                  to={'/recipes/' + dish.recipeId}
                  title={dish.name + ' · ' + dish.servings + ' servings'}
                >
                  {dish.name}
                </Link>
              </div>
            ))}
          </div>
          {proposal.enrichment && (
            <div className={css.ghMeta}>
              {Number(proposal.enrichment.fulfillmentPercent) > 0 && (
                <>
                  <Pantry value={proposal.enrichment.fulfillmentPercent} /> in pantry
                </>
              )}
              {proposal.enrichment.totalCost != null && (
                <span>
                  {Number(proposal.enrichment.fulfillmentPercent) > 0 ? '· ' : ''}
                  {money(
                    proposal.enrichment.totalCost,
                    week.currency,
                    proposal.enrichment.costIsPartial,
                  )}
                </span>
              )}
            </div>
          )}
          <details className={css.ghReasonFold}>
            <summary className={css.ghReasonSummary}>Why this?</summary>
            <p>{proposal.reasoning}</p>
            {proposal.dishes.map(
              (dish, i) =>
                dish.wasteContribution != null && (
                  <p key={i}>
                    <strong>{dish.name}</strong>
                    <br />
                    Waste {dish.wasteContribution} · Cost {dish.costContribution} (
                    {dish.costCompleteness}) · Variety {dish.varietyContribution}
                    {dish.metadataGaps.map((gap) => (
                      <small key={gap}>
                        <br />
                        {gap}
                      </small>
                    ))}
                  </p>
                ),
            )}
          </details>
          <div className={css.ghActs}>
            <button
              className={css.ghBtn + ' ' + css.accept}
              onClick={() => commit((p) => p.decide('accept', target))}
            >
              <Icon name="accept" />
              Accept
            </button>
          </div>
          <div className={css.ghActs + ' ' + css.ghActsIcons}>
            <button
              className={css.ghBtn}
              aria-label="Regenerate"
              title="Regenerate"
              onClick={() => commit((p) => p.generate(date, slotId))}
            >
              <Icon name="refresh" />
            </button>
            <button className={css.ghBtn} aria-label="Edit" title="Edit" onClick={edit}>
              <Icon name="edit" />
            </button>
            <button
              className={css.ghBtn + ' ' + css.reject}
              aria-label="Reject"
              title="Reject"
              onClick={() => commit((p) => p.decide('reject', target))}
            >
              <Icon name="close" />
            </button>
          </div>
        </>
      ) : meals.length ? (
        <button className={css.addMeal} aria-label="Add another meal" onClick={edit}>
          <Icon name="plus" />
          Add meal
        </button>
      ) : conflict ? (
        cell.hardConflict && (
          <button className={css.addMeal} onClick={edit}>
            Add a dish by hand
          </button>
        )
      ) : (
        <div className={css.emptyActs}>
          <button className={css.emptyAdd} aria-label="Add meal" title="Add meal" onClick={edit}>
            <Icon name="plus" />
          </button>
          <button className={css.emptyAuto} onClick={() => commit((p) => p.generate(date, slotId))}>
            <Icon name="spark" />
            Auto-fill
          </button>
        </div>
      )}
    </section>
  );
}

function MealCard({
  week,
  open,
  commit,
  meal,
  target,
}: Props & { meal: Schema['MealCellVm']; target: EditTarget }) {
  const { mealId } = meal;
  const photo =
    meal.dishes?.find((d) => d.hasPhoto && d.kind === 'recipe') ??
    meal.dishes?.find((d) => d.hasPhoto && d.photoRecipeId);

  const [broken, setBroken] = useState<string>();
  const imageId = photo?.photoRecipeId ?? photo?.itemId;
  const edit = () => open({ type: 'edit', target: { ...target, mealId } });
  const dishes = meal.dishes ?? [];
  const done = !!dishes.length && dishes.every((d) => d.cookedAt);
  const info = meal.enrichment;
  return (
    <article
      className={[css.mealCard, meal.note ? css.note : '', done ? css.cooked : ''].join(' ')}
      draggable
      onClick={(e) => {
        if (!(e.target as Element).closest('a,button')) edit();
      }}
      onDragStart={(e) => {
        e.dataTransfer.setData(dragType, mealId);
        e.dataTransfer.effectAllowed = 'move';
      }}
    >
      <div className={css.cardActions}>
        <button
          aria-label={
            'Open meal details — ' + (meal.note ?? meal.dishNames.join(', ')) + ' on ' + target.date
          }
          title="Edit"
          onClick={edit}
        >
          <Icon name="edit" />
        </button>
        <button aria-label="Move" title="Move" onClick={() => open({ type: 'move', mealId })}>
          <Icon name="move" />
        </button>
      </div>
      {meal.note ? (
        <>
          <div className={css.noteIco}>
            <Icon name="warn" />
          </div>
          <div className={css.noteTxt}>{meal.note}</div>
          <div className={css.noteSub}>Free note · no dishes</div>
        </>
      ) : (
        <>
          <div className={css.mcPhoto}>
            {imageId && imageId !== broken ? (
              <img
                className={css.mcPhotoImg}
                loading="lazy"
                alt=""
                onError={() => setBroken(imageId)}
                src={'/api/v1/recipes/' + imageId + '/photo'}
              />
            ) : (
              <div className={css.mcPhotoImg + ' ' + css.placeholder}>
                <Icon name="book" />
              </div>
            )}
            <div className={css.mcPhotoScrim} />
            {done ? (
              <span className={css.mcCooked}>
                <Icon name="accept" />
                Cooked
              </span>
            ) : (
              info?.hasExpiringIngredients && (
                <span className={css.mcSoon}>
                  <Icon name="warn" />
                  Use soon
                </span>
              )
            )}
          </div>
          <div className={css.mcBody}>
            <div className={css.mcDishes}>
              {dishes.map((d, i) => (
                <div className={css.mcDish} key={d.dishId}>
                  {i > 0 && <span className={css.mdPlus}>+</span>}
                  {d.kind === 'recipe' && d.hasResolvedRecipeName ? (
                    <Link
                      className={css.mdName + ' ' + css.mdRecipeLink}
                      title={d.name + ' · ' + d.servings + ' servings'}
                      to={'/recipes/' + d.itemId}
                    >
                      {d.name}
                    </Link>
                  ) : (
                    <span className={css.mdName}>
                      {d.name}
                      {d.kind === 'product' && ' · ' + d.quantity + ' ' + d.unitCode}
                    </span>
                  )}
                </div>
              ))}
            </div>
            <div className={css.mcSpacer} />
            <div className={css.mcBodyfoot}>
              <Pantry value={info?.fulfillmentPercent} />
              <span className={css.mcSep} />
              <span className={css.mcCost}>
                {money(info?.totalCost, week.currency, info?.costIsPartial)}
              </span>
            </div>
            <div className={css.mcAttRow}>
              <span className={css.mcAtt}>
                <Avatars week={week} ids={meal.effectiveAttendees} limit={3} />
              </span>
            </div>
          </div>
          {(meal.showCookStrip || dishes.some((d) => d.cookedAt)) && (
            <div className={css.mcCookStrip}>
              {dishes.map((dish) => {
                const { dishId } = dish;
                const recipe = dish.kind === 'recipe';
                const amount = recipe
                  ? dish.servings + ' srv'
                  : dish.quantity + ' ' + dish.unitCode;
                const params = new URLSearchParams({
                  servings: String(dish.servings),
                  plannedDishId: dishId,
                  eatingTonight: String(meal.eatingTonight),
                  week: week.weekStart,
                });
                if (dish.cookedAt)
                  return (
                    <div key={dishId} className={css.mcCookDone}>
                      <Icon name="accept" />
                      <span>
                        {recipe ? 'Cooked' : 'Eaten'} ·{' '}
                        {!recipe && dish.consumedQuantity != null
                          ? dish.consumedQuantity + ' ' + dish.consumedUnitCode
                          : amount}
                      </span>
                      <span className={css.doneMeta}>{dish.cookedAtLocalTime}</span>
                      {!recipe && meal.isToday && (
                        <button
                          className={css.undo}
                          onClick={() => commit((p) => p.undo(mealId, dishId))}
                        >
                          Undo eat
                        </button>
                      )}
                    </div>
                  );
                if (!meal.showCookStrip) return null;
                const label = (
                  <>
                    <Icon name={recipe ? 'cook' : 'eat'} />
                    <span className={css.actName}>
                      {recipe ? 'Cook' : 'Eat'}
                      {dishes.length > 1 ? ' ' + dish.name : ''}
                    </span>
                    <span className={css.actSrv}>{amount}</span>
                  </>
                );
                return recipe ? (
                  dish.hasResolvedRecipeName && (
                    <Link
                      key={dishId}
                      aria-label="Cook"
                      title={'Cook ' + dish.name}
                      className={css.mcCookAct}
                      to={'/recipes/' + dish.itemId + '/cook?' + params}
                    >
                      {label}
                    </Link>
                  )
                ) : (
                  <button
                    key={dishId}
                    className={css.mcCookAct + ' ' + css.eat}
                    aria-label="Eat"
                    title={'Eat ' + dish.name}
                    onClick={() =>
                      dish.needsEatConfirm
                        ? open({ type: 'eat', mealId, dishId })
                        : commit((p) => p.eat(mealId, dishId))
                    }
                  >
                    {label}
                  </button>
                );
              })}
            </div>
          )}
        </>
      )}
    </article>
  );
}
