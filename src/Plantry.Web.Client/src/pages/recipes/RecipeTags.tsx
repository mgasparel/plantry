import type { Schema } from '../../api/slice7';
import css from './Recipes.module.css';

const tagColors = [
  ['fish', '#4b9cd3'],
  ['poultry', '#e07b39'],
  ['meat', '#c0392b'],
  ['vegetarian', '#27ae60'],
  ['vegan', '#1abc9c'],
  ['dairy', '#8e44ad'],
  ['spicy', '#e74c3c'],
] as const;

export function TagLabel({ name }: { name: string }) {
  const text = name.toLowerCase();
  const color = tagColors.find(([hint]) => text.includes(hint))?.[1];
  return (
    <>
      <span aria-hidden="true" className={css.tagDot} style={{ backgroundColor: color }} />
      {name}
    </>
  );
}

export function TagFilters({
  tags,
  selected,
  onChange,
}: {
  tags: Schema['RecipeOption'][];
  selected: string;
  onChange: (tagId: string) => void;
}) {
  if (!tags.length) return null;
  return (
    <div role="group" aria-label="Recipe tags" className={css.tagFilters}>
      <button
        className={css.tag}
        type="button"
        aria-pressed={!selected}
        onClick={() => onChange('')}
      >
        All tags
      </button>
      {tags.map((tag) => (
        <button
          key={tag.id}
          className={css.tag}
          type="button"
          aria-pressed={selected === tag.id}
          onClick={() => onChange(selected === tag.id ? '' : tag.id)}
        >
          <TagLabel name={tag.name} />
        </button>
      ))}
    </div>
  );
}
