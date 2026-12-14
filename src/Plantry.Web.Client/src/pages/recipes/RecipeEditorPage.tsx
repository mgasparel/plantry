import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useLocation, useNavigate, useParams } from 'react-router-dom';
import { ApiError } from '../../api/client';
import { recipeApi, refreshRecipes, type EditorLine, type Schema } from '../../api/slice7';
import { Badge, Card, PageHeader, uiStyles as ui } from '../../components/ui/Primitives';
import { SearchableProductPicker } from '../../components/ui/SearchableProductPicker';
import { ErrorMessage, Options, ghost, primary, secondary, useDebounced } from './RecipeShared';
import css from './Recipes.module.css';

type Editor = Schema['RecipeEditorResponse'];
type Draft = Schema['RecipeEditInput'];
type Inclusion = Schema['InclusionRowInput'];
type Row = { key: string; line: EditorLine; anchor?: string } | { key: string; inclusion: Inclusion };

function sectionOf(row: Row) {
  return ('line' in row ? row.line : row.inclusion).groupHeading?.trim() ?? '';
}

function inSection(row: Row, groupHeading: string): Row {
  return 'line' in row
    ? { ...row, line: { ...row.line, groupHeading } }
    : { ...row, inclusion: { ...row.inclusion, groupHeading } };
}

// Details displays ungrouped rows first and then sections in first-appearance order.
// Group the union of ingredients and included recipes before assigning their shared ordinals.
function sectionOrder(rows: Row[]) {
  const sections = new Map<string, Row[]>([['', []]]);
  for (const row of rows) {
    const heading = sectionOf(row);
    const section = sections.get(heading);
    if (section) section.push(row);
    else sections.set(heading, [row]);
  }
  return Array.from(sections.values()).flat();
}

export function placeRow(rows: Row[], sourceKey: string, targetKey: string, after: boolean) {
  const source = rows.find((row) => row.key === sourceKey);
  const target = rows.find((row) => row.key === targetKey);
  if (!source || !target || source === target) return rows;
  const rest = rows.filter((row) => row !== source);
  rest.splice(rest.indexOf(target) + (after ? 1 : 0), 0, inSection(source, sectionOf(target)));
  return sectionOrder(rest);
}

export function initialRows(input: Draft): Row[] {
  // Tidy Up links use the persisted ordinal, shared with recipe inclusions. Keep it
  // stable while editing, even if the user moves a row or replaces its product.
  const ingredients = (input.lines ?? []).map((line, i) => ({
    key: 'line-' + i,
    anchor: line.ordinal == null ? undefined : 'ingredient-' + line.ordinal,
    line,
  }));
  const inclusions = (input.inclusions ?? []).map((inclusion, i) => ({
    key: 'included-' + i,
    inclusion,
  }));
  const ordinal = (r: Row) => Number(('line' in r ? r.line : r.inclusion).ordinal ?? 0);
  return sectionOrder([...ingredients, ...inclusions].sort((a, b) => ordinal(a) - ordinal(b)));
}

export function assembleDraft(input: Draft, rows: Row[]): Draft {
  const lines: EditorLine[] = [];
  const inclusions: Inclusion[] = [];
  sectionOrder(rows).forEach((row, ordinal) => {
    if ('line' in row) {
      const line = { ...row.line, ordinal };
      if (line.conversionLeftAmount != null && line.conversionRightAmount != null) {
        line.conversionLeftUnitId ??= line.unitId;
        line.conversionRightUnitId ??= line.newStapleDefaultUnitId ?? line.defaultUnitId;
      }
      lines.push(line);
    } else inclusions.push({ ...row.inclusion, ordinal });
  });
  return { ...input, lines, inclusions };
}

function readPhoto(file: File) {
  return new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '');
    reader.onerror = () => reject(new Error('Could not read this photo.'));
    reader.readAsDataURL(file);
  });
}

export function RecipeEditorPage() {
  const { id } = useParams();
  const { data, error } = useQuery({
    queryKey: ['recipes', 'editor', id],
    queryFn: () => recipeApi.editor(id),
    gcTime: 0,
  });
  if (!data) return error ? <ErrorMessage error={error} /> : <p role="status">Loading editor…</p>;
  return <EditForm key={id ?? 'new'} id={id} editor={data} />;
}

function EditForm({ id, editor }: { id?: string; editor: Editor }) {
  const { hash } = useLocation();
  const target = /^#ingredient-[0-9]+$/.test(hash) ? hash.slice(1) : null;
  useEffect(() => {
    if (target) document.getElementById(target)?.scrollIntoView({ block: 'center' });
  }, [target]);
  const [input, update] = useState(editor.input);
  const [photo, setPhoto] = useState<File>();
  const [rows, setRows] = useState(() => initialRows(editor.input));
  const [dragging, setDragging] = useState<string>();
  const [include, setInclude] = useState(false);
  const [search, setSearch] = useState('');
  const term = useDebounced(search);
  const options = useQuery({
    queryKey: ['recipes', 'search', term, id],
    queryFn: () => recipeApi.search(term, id),
    enabled: include,
  });
  const client = useQueryClient();
  const navigate = useNavigate();
  const back = id ? '/recipes/' + id : '/recipes';
  const set = (patch: Partial<Draft>) => update((prev) => ({ ...prev, ...patch }));
  const save = useMutation({
    mutationFn: async () =>
      recipeApi.save(id, {
        input: assembleDraft(input, rows),
        photo: photo ? await readPhoto(photo) : null,
      }),
    onSuccess: (saved) => {
      refreshRecipes(client);
      navigate('/recipes/' + saved.id, { state: { saved }, replace: true });
    },
  });
  const gaps = save.error instanceof ApiError ? save.error.problem?.ordinals : null;
  const submit = (e: React.FormEvent) => {
    e.preventDefault();
    setRows(sectionOrder(rows));
    if (!save.isPending) save.mutate();
  };
  const move = (sourceKey: string, target: Row | undefined, after: boolean) => {
    if (target) setRows((prev) => placeRow(prev, sourceKey, target.key, after));
  };
  const servingsChanged = !!id && Number(input.defaultServings) !== Number(editor.originalServings);
  function addLine(create: boolean) {
    const line: EditorLine = create
      ? { newStapleName: '', newIsTracked: true, quantity: 1 }
      : { quantity: 1 };
    setRows(sectionOrder([...rows, { key: crypto.randomUUID(), line }]));
  }
  return (
    <form onSubmit={submit} className={css.stack}>
      <PageHeader
        title={id ? 'Edit recipe' : 'New recipe'}
        backTo={back}
        backLabel={id ? 'Recipe' : 'Recipes'}
      />
      <fieldset disabled={save.isPending} className={css.fieldset}>
        <Card title="Recipe details">
          <div className={css.fields}>
            <label>
              Recipe name
              <input
                className={ui.input}
                required
                value={input.name ?? ''}
                onChange={(e) => set({ name: e.target.value })}
              />
            </label>
            <label>
              Servings
              <input
                className={ui.input}
                required
                type="number"
                min={1}
                value={input.defaultServings ?? ''}
                onChange={(e) => set({ defaultServings: e.target.value })}
              />
            </label>
            <label>
              Cook time (minutes)
              <input
                className={ui.input}
                min={1}
                type="number"
                value={input.cookTimeMinutes ?? ''}
                onChange={(e) => set({ cookTimeMinutes: e.target.value || null })}
              />
            </label>
            <label>
              Source
              <input
                className={ui.input}
                value={input.source ?? ''}
                onChange={(e) => set({ source: e.target.value })}
              />
            </label>
            <label>
              Photo
              <input
                type="file"
                accept="image/jpeg,image/png,image/webp,image/heif,image/heic"
                onChange={(e) => setPhoto(e.target.files?.[0])}
              />
            </label>
            {editor.hasPhoto && id && (
              <img src={recipeApi.photo(id)} alt="Current recipe" className={css.thumb} />
            )}
          </div>
          <label className={ui.checkboxRow}>
            <input
              type="checkbox"
              checked={input.isPlated}
              onChange={(e) => set({ isPlated: e.target.checked })}
            />
            Plated meal · available for automatic planning
          </label>
          {servingsChanged && (
            <div className={css.stack}>
              <label className={ui.checkboxRow}>
                <input
                  type="checkbox"
                  checked={input.scaleMode === 0}
                  onChange={(e) => set({ scaleMode: e.target.checked ? 0 : 1 })}
                />
                Scale ingredients proportionally from {editor.originalServings} servings
              </label>
              {input.scaleMode !== 0 && editor.includedByNames.length > 0 && (
                <span role="status">
                  Keeping the amounts changes each serving in {editor.includedByNames.join(', ')}.
                </span>
              )}
            </div>
          )}
        </Card>
        <Card title="Ingredients">
          <div className={css.stack}>
            {rows.map((row, i) => {
              const replace = (next: Row) =>
                setRows((prev) => prev.map((r) => (r.key === row.key ? next : r)));
              const item = 'line' in row ? row.line : row.inclusion;
              const anchor = 'line' in row ? row.anchor : undefined;
              return (
                <section
                  key={row.key}
                  id={anchor}
                  data-highlighted={anchor === target || undefined}
                  className={css.row}
                  aria-label={'Recipe row ' + (i + 1)}
                  onDragOver={(e) => e.preventDefault()}
                  onDrop={(e) => {
                    e.preventDefault();
                    if (dragging != null) {
                      const { top, height } = e.currentTarget.getBoundingClientRect();
                      move(dragging, row, e.clientY >= top + height / 2);
                    }
                    setDragging(undefined);
                  }}
                >
                  <div className={css.actions}>
                    <span
                      className={css.handle}
                      draggable
                      onDragStart={(e) => {
                        e.dataTransfer.setData('text/plain', row.key);
                        setDragging(row.key);
                      }}
                      onDragEnd={() => setDragging(undefined)}
                    >
                      ⠿ {i + 1}
                    </span>
                    <button
                      type="button"
                      className={ghost}
                      disabled={!i}
                      onClick={() => move(row.key, rows[i - 1], false)}
                      aria-label="Move up"
                    >
                      ↑
                    </button>
                    <button
                      type="button"
                      className={ghost}
                      disabled={i === rows.length - 1}
                      onClick={() => move(row.key, rows[i + 1], true)}
                      aria-label="Move down"
                    >
                      ↓
                    </button>
                    <button
                      type="button"
                      className={ghost}
                      onClick={() => setRows(rows.filter((r) => r !== row))}
                    >
                      Remove
                    </button>
                  </div>
                  <label className={ui.field}>
                    Section
                    <input
                      className={ui.input}
                      value={item.groupHeading ?? ''}
                      placeholder="Optional section heading"
                      onChange={(e) => {
                        replace(inSection(row, e.target.value));
                      }}
                    />
                  </label>
                  {'line' in row ? (
                    <IngredientEditor
                      rowKey={row.key}
                      line={row.line}
                      editor={editor}
                      conversionRequired={Array.isArray(gaps) && gaps.includes(i)}
                      change={(line) => replace({ ...row, line })}
                    />
                  ) : (
                    <div className={css.fields}>
                      <strong>{row.inclusion.subName}</strong>
                      <label>
                        Included servings
                        <input
                          className={ui.input}
                          type="number"
                          required
                          min="0.0001"
                          step="any"
                          value={row.inclusion.servings ?? ''}
                          onChange={(e) =>
                            replace({
                              ...row,
                              inclusion: { ...row.inclusion, servings: e.target.value },
                            })
                          }
                        />
                      </label>
                      <span className={ui.hint}>
                        {row.inclusion.subDefaultServings} servings per batch
                      </span>
                    </div>
                  )}
                </section>
              );
            })}
            <div className={css.actions}>
              <button className={secondary} type="button" onClick={() => addLine(false)}>
                Add ingredient
              </button>
              <button className={secondary} type="button" onClick={() => addLine(true)}>
                Create product
              </button>
              <button className={secondary} type="button" onClick={() => setInclude(!include)}>
                Include recipe
              </button>
            </div>
            {include && (
              <div className={css.stack}>
                <input
                  type="search"
                  className={ui.input}
                  value={search}
                  aria-label="Search recipes"
                  onChange={(e) => setSearch(e.target.value)}
                />
                <ErrorMessage error={options.error} />
                {options.data?.length === 0 && <p>No matching recipes.</p>}
                {options.data?.map((opt) => (
                  <button
                    key={opt.id}
                    type="button"
                    className={secondary}
                    onClick={() => {
                      setRows(
                        sectionOrder([
                          ...rows,
                          {
                            key: crypto.randomUUID(),
                            inclusion: {
                              subRecipeId: opt.id,
                              subName: opt.name,
                              subDefaultServings: opt.defaultServings,
                              servings: opt.defaultServings,
                            },
                          },
                        ]),
                      );
                      setInclude(false);
                      setSearch('');
                    }}
                  >
                    {opt.name} · {opt.defaultServings} servings
                  </button>
                ))}
              </div>
            )}
          </div>
        </Card>
        <Card title="Directions">
          <label className={ui.field}>
            Use a blank line between steps and # for section headings.
            <textarea
              rows={7}
              className={ui.input}
              value={input.directions ?? ''}
              onChange={(e) => set({ directions: e.target.value })}
            />
          </label>
        </Card>
        <Card title="Yield">
          <label className={ui.checkboxRow}>
            <input
              type="checkbox"
              checked={input.yieldEnabled}
              onChange={(e) =>
                set({
                  yieldEnabled: e.target.checked,
                  yieldQuantity: input.yieldQuantity ?? input.defaultServings,
                  yieldUnitId: input.yieldUnitId ?? editor.servingUnitId,
                })
              }
            />
            This recipe produces a pantry item
          </label>
          {input.yieldEnabled && (
            <div className={css.fields}>
              <label>
                Yield quantity
                <input
                  className={ui.input}
                  required
                  type="number"
                  min="0.0001"
                  step="any"
                  value={input.yieldQuantity ?? ''}
                  onChange={(e) => set({ yieldQuantity: e.target.value || null })}
                />
              </label>
              <label>
                Yield unit
                <select
                  className={ui.select}
                  required
                  value={input.yieldUnitId ?? ''}
                  onChange={(e) => set({ yieldUnitId: e.target.value })}
                >
                  <option value="">Select unit</option>
                  <Options options={editor.units} />
                </select>
              </label>
            </div>
          )}
        </Card>
        <Tags input={input} set={set} editor={editor} rows={rows} />
        <div className={css.sticky}>
          <ErrorMessage error={save.error} />
          <div className={css.actions}>
            <button
              type="submit"
              className={primary}
              disabled={
                rows.length === 0 ||
                rows.some((r) => 'line' in r && !r.line.productId && r.line.newStapleName == null)
              }
            >
              {save.isPending ? 'Saving…' : 'Save recipe'}
            </button>
            <Link className={ghost} to={back}>
              Cancel
            </Link>
          </div>
        </div>
      </fieldset>
    </form>
  );
}

const clearConversion: Partial<EditorLine> = {
  conversionLeftAmount: null,
  conversionLeftUnitId: null,
  conversionRightAmount: null,
  conversionRightUnitId: null,
  conversionFactor: null,
};

function IngredientEditor({
  rowKey,
  line,
  editor,
  change,
  conversionRequired,
}: {
  rowKey: string;
  line: EditorLine;
  editor: Editor;
  change: (item: EditorLine) => void;
  conversionRequired: boolean;
}) {
  const create = line.newStapleName != null;
  const stockId = line.newStapleDefaultUnitId ?? line.defaultUnitId;
  const conversionQuery = new URLSearchParams();
  if (line.productId) conversionQuery.set('productId', line.productId);
  else if (stockId) conversionQuery.set('defaultUnitId', stockId);
  if (line.unitId) conversionQuery.set('fromUnitId', line.unitId);
  const params = conversionQuery.toString();
  const conversion = useQuery({
    queryKey: ['recipes', 'conversion', params],
    queryFn: () => recipeApi.check(params),
    enabled: !!line.unitId && !!stockId && line.unitId !== stockId && !line.isUntracked,
  });
  const gap = conversion.data;
  const set = (patch: Partial<EditorLine>) => change({ ...line, ...patch });
  const tracked = create ? line.newIsTracked : !line.isUntracked;
  return (
    <div className={css.stack}>
      {create ? (
        <div className={css.fields}>
          <label>
            Product name
            <input
              required
              className={ui.input}
              value={line.newStapleName ?? ''}
              onChange={(e) => set({ newStapleName: e.target.value })}
            />
          </label>
          <label>
            Stock unit
            <select
              className={ui.select}
              required
              value={stockId ?? ''}
              onChange={(e) =>
                set({
                  newStapleDefaultUnitId: e.target.value || null,
                  unitId: tracked ? line.unitId || e.target.value || null : line.unitId,
                  ...clearConversion,
                })
              }
            >
              <option value="">Select unit</option>
              <Options options={editor.units} />
            </select>
          </label>
          <label className={ui.checkboxRow}>
            <input
              type="checkbox"
              checked={!!line.newIsTracked}
              onChange={(e) =>
                set({
                  newIsTracked: e.target.checked,
                  isUntracked: !e.target.checked,
                  ...(!e.target.checked
                    ? {
                        newGroupId: null,
                        newGroupName: null,
                        newStapleCategoryId: null,
                        newStapleDefaultLocationId: null,
                      }
                    : {}),
                  quantity: e.target.checked ? 1 : null,
                  unitId: e.target.checked ? stockId : null,
                  ...clearConversion,
                })
              }
            />
            Track stock
          </label>
          {tracked && (
            <>
              <label>
                Product group
                <select
                  className={ui.select}
                  value={line.newGroupId ?? (line.newGroupName != null ? 'new' : '')}
                  onChange={(e) =>
                    set({
                      newGroupId: e.target.value === 'new' ? null : e.target.value || null,
                      newGroupName: e.target.value === 'new' ? '' : null,
                    })
                  }
                >
                  <option value="">Standalone product</option>
                  <option value="new">New product group</option>
                  <Options options={editor.groups} />
                </select>
              </label>
              {line.newGroupName != null && (
                <label>
                  Group name
                  <input
                    required
                    className={ui.input}
                    value={line.newGroupName}
                    onChange={(e) => set({ newGroupName: e.target.value })}
                  />
                </label>
              )}
              <label>
                Category
                <select
                  className={ui.select}
                  value={line.newStapleCategoryId ?? ''}
                  onChange={(e) => set({ newStapleCategoryId: e.target.value || null })}
                >
                  <option value="">No category</option>
                  <Options options={editor.categories} />
                </select>
              </label>
              <label>
                Default location
                <select
                  className={ui.select}
                  value={line.newStapleDefaultLocationId ?? ''}
                  onChange={(e) => set({ newStapleDefaultLocationId: e.target.value || null })}
                >
                  <option value="">No location</option>
                  <Options options={editor.locations} />
                </select>
              </label>
            </>
          )}
        </div>
      ) : (
        <SearchableProductPicker
          id={'ingredient-' + rowKey}
          label="Product"
          selectedId={line.productId ?? ''}
          selectedName={line.productName ?? ''}
          onSelect={(p) =>
            change({
              groupHeading: line.groupHeading,
              productId: p?.id,
              productName: p?.name,
              defaultUnitId: p?.defaultUnitId,
              isUntracked: !p?.trackStock,
              quantity: p?.trackStock ? (line.quantity ?? 1) : null,
              unitId: p?.trackStock ? p.defaultUnitId : null,
            })
          }
        />
      )}
      <div className={css.fields}>
        <label>
          Quantity
          <input
            type="number"
            min="0.0001"
            step="any"
            className={ui.input}
            required={tracked || !!line.unitId}
            value={line.quantity ?? ''}
            onChange={(e) => set({ quantity: e.target.value || null })}
          />
        </label>
        <label>
          Recipe unit
          <select
            className={ui.select}
            required={tracked || line.quantity != null}
            value={line.unitId ?? ''}
            onChange={(e) => set({ unitId: e.target.value || null, ...clearConversion })}
          >
            <option value="">{tracked ? 'Select unit' : 'To taste'}</option>
            <Options options={editor.units} />
          </select>
        </label>
      </div>
      <ErrorMessage error={conversion.error} />
      {gap?.needsConversion &&
        (gap.defaultUnitMissing || gap.recipeUnitMissing ? (
          <p role="alert">A unit is missing. Choose a valid recipe or stock unit.</p>
        ) : (
          <div className={css.stack}>
            <Badge tone={conversionRequired ? 'danger' : 'warning'}>Unit conversion</Badge>
            <div className={css.fields}>
              <label>
                Recipe amount
                <input
                  className={ui.input}
                  type="number"
                  min="0.0001"
                  step="any"
                  required={conversionRequired || line.conversionRightAmount != null}
                  value={line.conversionLeftAmount ?? ''}
                  onChange={(e) => set({ conversionLeftAmount: e.target.value || null })}
                />
              </label>
              <label>
                From unit
                <select
                  className={ui.select}
                  value={line.conversionLeftUnitId ?? line.unitId ?? ''}
                  onChange={(e) => set({ conversionLeftUnitId: e.target.value })}
                >
                  {gap.recipeUnits?.map((u) => (
                    <option key={u.id} value={u.id}>
                      {u.code}
                    </option>
                  ))}
                </select>
              </label>
              <label>
                Stock amount
                <input
                  className={ui.input}
                  type="number"
                  min="0.0001"
                  step="any"
                  required={conversionRequired || line.conversionLeftAmount != null}
                  value={line.conversionRightAmount ?? ''}
                  onChange={(e) => set({ conversionRightAmount: e.target.value || null })}
                />
              </label>
              <label>
                To unit
                <select
                  className={ui.select}
                  value={line.conversionRightUnitId ?? stockId ?? ''}
                  onChange={(e) => set({ conversionRightUnitId: e.target.value })}
                >
                  {gap.stockUnits?.map((u) => (
                    <option key={u.id} value={u.id}>
                      {u.code}
                    </option>
                  ))}
                </select>
              </label>
            </div>
          </div>
        ))}
    </div>
  );
}

function Tags({
  input,
  editor,
  rows,
  set,
}: {
  input: Draft;
  editor: Editor;
  rows: Row[];
  set: (patch: Partial<Draft>) => void;
}) {
  const ids = input.tagIds ?? [];
  const chosen = ids.map((id, i) => ({
    id,
    name: editor.tags.find((t) => t.id === id)?.name ?? input.tagNames?.[i] ?? id,
  }));
  const pending = input.newTags ?? [];
  const names = [...chosen.map((tag) => tag.name), ...pending.map((t) => t.name ?? '')];
  const productIds = rows.flatMap((r) =>
    'line' in r && r.line.productId ? [r.line.productId] : [],
  );
  const key = useDebounced(JSON.stringify({ productIds, appliedTagNames: names }), 500);
  const suggestions = useQuery({
    queryKey: ['recipes', 'suggest', key],
    queryFn: () => recipeApi.suggest(JSON.parse(key)),
    enabled:
      editor.tagSuggestionEligible &&
      productIds.length > 0 &&
      JSON.parse(key).productIds.length > 0,
    retry: false,
    staleTime: 60000,
  });
  const add = (id: string) => set({ tagIds: [...ids, id] });
  return (
    <Card title="Tags">
      <div className={css.stack}>
        <select
          className={ui.select}
          aria-label="Add tag"
          value=""
          onChange={(e) => add(e.target.value)}
        >
          <option disabled value="">
            Add a tag
          </option>
          <Options options={editor.tags.filter((tag) => !ids.includes(tag.id))} />
        </select>
        <div className={css.actions}>
          {chosen.map((t) => (
            <button
              className={css.tag}
              type="button"
              key={t.id}
              onClick={() => set({ tagIds: ids.filter((id) => id !== t.id) })}
            >
              {t.name} ×
            </button>
          ))}
          {pending.map((t) => (
            <button
              className={css.tag}
              type="button"
              key={t.name}
              onClick={() => set({ newTags: pending.filter((x) => x !== t) })}
            >
              {t.name} ×
            </button>
          ))}
        </div>
        {!!suggestions.data?.length && (
          <div className={css.actions}>
            Suggested
            {suggestions.data
              .filter((t) => !names.includes(t.name))
              .map((t) => (
                <button
                  className={secondary}
                  type="button"
                  key={t.name}
                  onClick={() =>
                    t.existingTagId
                      ? add(t.existingTagId)
                      : set({ newTags: [...pending, { name: t.name, category: t.category }] })
                  }
                >
                  + {t.name}
                </button>
              ))}
          </div>
        )}
      </div>
    </Card>
  );
}
