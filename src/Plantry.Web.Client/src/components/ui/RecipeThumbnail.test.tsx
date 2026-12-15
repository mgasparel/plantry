import { expect, it } from 'vitest';
import { fireEvent, render } from '@testing-library/react';
import { RecipeThumbnail } from './RecipeThumbnail';
import bowl from './recipe-bowl.svg';

it('shows a new photo after a different photo failed', () => {
  const { container, rerender } = render(<RecipeThumbnail src="/a.jpg" className="cover" />);
  fireEvent.error(container.querySelector('img')!);
  expect(container.querySelector('img')).toHaveAttribute('src', bowl);
  rerender(<RecipeThumbnail src="/b.jpg" className="cover" />);
  expect(container.querySelector('img')).toHaveAttribute('src', '/b.jpg');
});
