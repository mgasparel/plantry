import { Link } from 'react-router-dom';
import type { Commit, EditTarget, Schema, Week } from '../../api/slice8';
import { Badge, uiStyles as ui } from '../../components/ui/Primitives';
import { ghost, secondary, primary } from '../recipes/RecipeShared';
import { Summary } from './MealEditor';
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
const small = ghost + ' ' + ui.btnSm;
const action = secondary + ' ' + ui.btnSm;
const dragType = 'application/x-plantry-meal';

export function WeekGrid(props: Props) {
  const { week, commit } = props;
  if (!week.slots.length) return <Link to="/settings/meal-slots">Add meal slots</Link>;
  return (
    <div className={css.grid}>
      {week.days.map((day) => (
        <section className={day.isToday ? css.today : css.day} key={day.dateIso}>
          <div className={css.row}>
            <h2>
              {day.dayName} · {day.dateLabel}
            </h2>
            {day.isToday && <Badge tone="accent">Today</Badge>}
            <button
              className={small}
              aria-label={'Auto-fill ' + day.dayName}
              onClick={() => commit((p) => p.generate(day.dateIso))}
            >
              Auto-fill
            </button>
          </div>
          {week.cells
            .filter((c) => c.date === day.dateIso)
            .map((cell) => (
              <MealCell key={cell.slotId} {...props} cell={cell} />
            ))}
        </section>
      ))}
    </div>
  );
}

function MealCell({ cell, ...props }: Props & { cell: Schema['PlannerWeekCell'] }) {
  const { week, commit, open } = props;
  const { date, slotId, proposal } = cell;
  const target = { date, slotId };
  const slot = week.slots.find((s) => s.id === slotId)!;
  return (
    <section
      className={css.cell}
      aria-label={slot.label + ' ' + date}
      onDragOver={(e) => {
        if (e.dataTransfer.types.includes(dragType)) e.preventDefault();
      }}
      onDrop={(e) => {
        const id = e.dataTransfer.getData(dragType);
        if (id && !cell.meals.some((m) => m.mealId === id)) {
          e.preventDefault();
          commit((p) => p.move(id, target));
        }
      }}
    >
      <div className={css.row}>
        <strong>{slot.label}</strong>
        {!cell.meals.length && !proposal && (
          <button className={small} onClick={() => commit((p) => p.generate(date, slotId))}>
            Suggest
          </button>
        )}
      </div>
      {cell.meals.map((meal) => (
        <MealCard key={meal.mealId} meal={meal} {...props} target={target} />
      ))}
      {cell.hardConflict && (
        <p>
          Conflicting dietary requirements.{' '}
          <Link to="/settings/meal-slots">Adjust attendees</Link>
        </p>
      )}
      {cell.unfulfillable && (
        <p>
          No matching recipe{cell.missingTag ? ' for ' + cell.missingTag : ''}.{' '}
          <Link to="/recipes/new">Create a recipe</Link>
        </p>
      )}
      {proposal ? (
        <div className={css.draft}>
          <Badge tone="accent">Proposed</Badge>
          {proposal.dishes.map((dish, i) => (
            <div key={i}>
              <Link to={'/recipes/' + dish.recipeId}>{dish.name}</Link> · {dish.servings} servings
            </div>
          ))}
          {proposal.enrichment && <Summary data={proposal.enrichment} currency={week.currency} />}
          <details>
            <summary>Why this?</summary>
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
          <div className={css.row}>
            <button
              className={primary + ' ' + ui.btnSm}
              onClick={() => commit((p) => p.decide('accept', target))}
            >
              Accept
            </button>
            <button className={small} onClick={() => commit((p) => p.decide('reject', target))}>
              Reject
            </button>
            <button className={small} onClick={() => commit((p) => p.generate(date, slotId))}>
              Regenerate
            </button>
            <button className={small} onClick={() => open({ type: 'edit', target })}>
              Edit
            </button>
          </div>
        </div>
      ) : (
        <button className={action} onClick={() => open({ type: 'edit', target })}>
          {cell.meals.length ? 'Add another meal' : 'Add meal'}
        </button>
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
  return (
    <article
      draggable
      onDragStart={(e) => {
        e.dataTransfer.setData(dragType, mealId);
        e.dataTransfer.effectAllowed = 'move';
      }}
      className={css.panel}
    >
      {photo && (
        <img
          className={css.photo}
          loading="lazy"
          alt=""
          onError={(e) => {
            e.currentTarget.hidden = true;
          }}
          src={'/api/v1/recipes/' + (photo.photoRecipeId ?? photo.itemId) + '/photo'}
        />
      )}
      {meal.note && <strong>{meal.note}</strong>}
      {meal.dishes?.map((dish) => {
        const recipe = dish.kind === 'recipe';
        const { dishId } = dish;
        const cookQuery = new URLSearchParams({
          servings: String(dish.servings),
          plannedDishId: dishId,
          eatingTonight: String(meal.eatingTonight),
          week: week.weekStart,
        });
        return (
          <div key={dishId} className={css.stack}>
            <div>
              {recipe && dish.hasResolvedRecipeName ? (
                <Link to={'/recipes/' + dish.itemId}>{dish.name}</Link>
              ) : (
                <strong>{dish.name}</strong>
              )}
              {' · '}
              {recipe ? dish.servings + ' servings' : dish.quantity + ' ' + dish.unitCode}
            </div>
            {dish.cookedAt ? (
              <div className={css.row}>
                <Badge tone="success">
                  {recipe ? 'Cooked' : 'Eaten'}
                  {!recipe && dish.consumedQuantity != null
                    ? ' · ' + dish.consumedQuantity + ' ' + dish.consumedUnitCode
                    : ''}{' '}
                  {dish.cookedAtLocalTime}
                </Badge>
                {!recipe && meal.isToday && (
                  <button className={small} onClick={() => commit((p) => p.undo(mealId, dishId))}>
                    Undo eat
                  </button>
                )}
              </div>
            ) : (
              meal.showCookStrip &&
              (recipe ? (
                dish.hasResolvedRecipeName && (
                  <Link className={action} to={'/recipes/' + dish.itemId + '/cook?' + cookQuery}>
                    Cook
                  </Link>
                )
              ) : (
                <button
                  className={action}
                  onClick={() =>
                    dish.needsEatConfirm
                      ? open({ type: 'eat', mealId, dishId })
                      : commit((p) => p.eat(mealId, dishId))
                  }
                >
                  Eat
                </button>
              ))
            )}
          </div>
        );
      })}
      {meal.enrichment && <Summary data={meal.enrichment} currency={week.currency} />}
      <small>
        {week.members
          .filter((m) => meal.effectiveAttendees.includes(m.userId))
          .map((m) => m.displayName)
          .join(', ') || 'No attendees'}
      </small>
      <div className={css.row}>
        <button
          className={small}
          onClick={() => open({ type: 'edit', target: { ...target, mealId } })}
        >
          Edit
        </button>
        <button className={small} onClick={() => open({ type: 'move', mealId })}>
          Move
        </button>
        <button className={small} onClick={() => commit((p) => p.clear(mealId))}>
          Clear
        </button>
      </div>
    </article>
  );
}
