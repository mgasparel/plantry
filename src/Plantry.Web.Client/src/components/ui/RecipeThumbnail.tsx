import { useState } from 'react';
import bowl from './recipe-bowl.svg';
import css from './RecipeThumbnail.module.css';

type Props = {
  src?: string | null;
  className?: string;
  alt?: string;
  loading?: 'eager' | 'lazy';
};

export function RecipeThumbnail({ src, className = '', alt = '', loading }: Props) {
  const [failed, setFailed] = useState<string>();
  if (!src || src === failed) {
    return <img className={className + ' ' + css.bowl} src={bowl} alt="" data-placeholder="" />;
  }
  return (
    <img
      key={src}
      src={src}
      alt={alt}
      loading={loading}
      className={className}
      onError={() => setFailed(src)}
    />
  );
}
