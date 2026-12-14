import { Link } from 'react-router-dom';
import type { CookLine } from '../../api/slice7';
import { Icon, Stepper, smallButton } from './CookControls';
import { amount } from './RecipeShared';
import css from './RecipeCook.module.css';

export type LineEdit = { skip?: boolean; quantity?: string; selection?: string };

export function useUpZone(stock: number, quantity: number) {
  const left = stock - quantity;
  return left > 1e-9 && left <= stock * 0.1 + 1e-9;
}

function Status({ line }: { line: CookLine }) {
  const [name, label, color] = line.isUnitGap
    ? (['info', 'Needs unit conversion', css.ingStatusUnitgap] as const)
    : line.isShortfall
      ? (['alert', 'Shortfall', css.ingStatusShortfall] as const)
      : (['check', 'In stock', css.ingStatusOk] as const);
  return (
    <div className={css.ingStatus + ' ' + color} role="img" aria-label={label}>
      <Icon name={name} />
    </div>
  );
}

function Choices({
  line,
  selection,
  modified,
  disabled,
  choose,
}: {
  line: CookLine;
  selection: string;
  modified: boolean;
  disabled: boolean;
  choose: (id: string) => void;
}) {
  if (!line.variantOptions.length && !line.substitutes?.length) return null;
  return (
    <div className={css.picker}>
      {!!line.variantOptions.length && (
        <>
          <div className={css.pickerLabel}>Choose variant</div>
          <div className={css.suggestOpts}>
            {line.variantOptions.map((v) => (
              <button
                key={v.variantId}
                type="button"
                className={css.suggestOpt}
                disabled={!v.isCompatible || disabled}
                title={
                  v.isCompatible ? undefined : 'Unit incompatible — cannot use for this ingredient'
                }
                aria-pressed={selection === v.variantId}
                onClick={() => choose(v.variantId)}
              >
                {selection === v.variantId && <Icon name="check" />}
                {v.variantName}
                {Number(v.availableQuantity) > 0 ? (
                  <span className={css.rk}>
                    {amount(Number(v.availableQuantity))} {v.unitCode}
                  </span>
                ) : (
                  v.isCompatible && <span className={css.rk}>none</span>
                )}
                {!v.isCompatible ? (
                  <span className={css.pickerIncompat}>unit mismatch</span>
                ) : (
                  v.isAutoSelected && <span className={css.rk}>best</span>
                )}
              </button>
            ))}
          </div>
        </>
      )}
      {!!line.substitutes?.length && (
        <>
          <div className={css.pickerLabel + ' ' + css.pickerLabelSubstitute}>Or substitute</div>
          <div className={css.suggestOpts}>
            {line.substitutes.map((s) => (
              <button
                key={s.productId}
                type="button"
                className={css.suggestOpt + ' ' + css.suggestOptSubstitute}
                disabled={disabled}
                aria-pressed={selection === s.productId}
                onClick={() => choose(s.productId)}
              >
                {selection === s.productId && <Icon name="check" />}
                {s.productName}
                <span className={css.rk}>
                  {Number(s.availableQuantity) > 0
                    ? amount(Number(s.availableQuantity)) + ' ' + s.unitCode
                    : 'none'}
                </span>
                {/* The server's estimate applies only to the scaled recipe quantity. */}
                {!modified && (
                  <span className={css.rk + ' ' + css.pickerDeduct}>
                    will use ~{amount(Number(s.deductQuantity))} {s.unitCode}
                  </span>
                )}
              </button>
            ))}
          </div>
        </>
      )}
    </div>
  );
}

export function CookIngredient({
  line,
  edit,
  update,
  groupSkipped,
}: {
  line: CookLine;
  edit: LineEdit;
  update: (patch: LineEdit) => void;
  groupSkipped: boolean;
}) {
  const display = line.displayQuantity ?? amount(Number(line.scaledQuantity));
  const unit = line.displayUnitCode ?? line.unitCode;
  if (line.isUntracked)
    return (
      <div role="listitem" className={css.ingRow + ' ' + css.ingRowUntracked}>
        <div className={css.ingRowName}>{line.productName}</div>
        <div className={css.ingRowSub}>
          {line.scaledQuantity == null ? (
            'to taste'
          ) : (
            <>
              untracked · {display} {unit}
            </>
          )}
        </div>
      </div>
    );
  const disabled = groupSkipped || !!edit.skip;
  const selection =
    edit.selection ?? line.variantOptions.find((v) => v.isAutoSelected)?.variantId ?? '';
  const substitute = (id: string) => line.substitutes?.some((s) => s.productId === id);
  const stock = Number(line.availableQuantity);
  const limit = line.isUseUpEligible && !substitute(selection) ? stock : undefined;
  const qty = edit.quantity ?? String(line.scaledQuantity ?? '');
  const modified = qty !== '' && Number(qty) !== Number(line.scaledQuantity);
  const usingAll =
    !disabled && limit != null && limit > Number(line.scaledQuantity) && Number(qty) >= limit;
  function choose(id: string) {
    update({
      selection: id,
      quantity:
        line.isUseUpEligible && Number(qty) > stock && !substitute(id)
          ? String(stock)
          : edit.quantity,
    });
  }
  return (
    <div role="listitem" className={css.ingRow + (disabled ? ' ' + css.ingRowSkipped : '')}>
      <Status line={line} />
      <div className={css.ingRowBody}>
        <div className={css.ingRowName}>
          {line.productName}
          {line.isShortfall && line.scaledQuantity != null && line.availableQuantity != null && (
            <span className={css.shortfallTag}>
              have {amount(stock)} / need {amount(Number(line.scaledQuantity))} {line.unitCode}
            </span>
          )}
          {line.isUnitGap && line.stockQuantity != null && (
            <span className={css.unitgapTag}>
              {amount(Number(line.stockQuantity))} {line.stockUnitCode} on hand · no {line.unitCode}
              ↔{line.stockUnitCode} conversion
            </span>
          )}
        </div>
        {line.isUnitGap && (
          <Link to={'/catalog/products/' + line.productId} className={css.unitgapLink}>
            Add conversion
            <Icon name="chevron" />
          </Link>
        )}
        {line.scaledQuantity != null && (
          <div>
            <span className={usingAll ? css.ingRowQtyDisplayOverride : undefined}>
              {modified ? qty : display} {modified ? line.unitCode : unit}
            </span>
            <div className={css.ingRowQtyEdit}>
              <Stepper
                label={'Use ' + line.productName}
                disabled={disabled}
                value={qty}
                max={limit}
                onChange={(quantity) => update({ quantity })}
              />
              {line.unitCode && <span className={css.ingRowUnit}>{line.unitCode}</span>}
            </div>
            {!disabled && limit != null && useUpZone(limit, Number(qty)) && (
              <button
                type="button"
                className={css.useup}
                title={'Consume the full ' + amount(limit) + ' ' + line.unitCode + ' on hand'}
                onClick={() => update({ quantity: String(limit) })}
              >
                <Icon name="sparkle" />
                Use it up
                <span className={css.useupLeft}>
                  · only {Number((limit - Number(qty)).toFixed(3))} {line.unitCode} would be left
                </span>
              </button>
            )}
            {usingAll && (
              <span className={css.useupChip}>
                <Icon name="check" />
                Using all {amount(stock)} {line.unitCode} on hand
                <button type="button" onClick={() => update({ quantity: undefined })}>
                  Undo
                </button>
              </span>
            )}
          </div>
        )}
        <Choices
          line={line}
          selection={selection}
          modified={modified}
          disabled={disabled}
          choose={choose}
        />
      </div>
      <div className={css.ingRowActions}>
        <button
          type="button"
          className={smallButton + ' ' + css.skipBtn}
          disabled={groupSkipped}
          aria-pressed={!!edit.skip}
          onClick={() => update({ skip: !edit.skip })}
        >
          {edit.skip ? 'Undo' : 'Skip'}
        </button>
      </div>
      {disabled && <div className={css.ingRowSkipOverlay}>Skipped</div>}
    </div>
  );
}
