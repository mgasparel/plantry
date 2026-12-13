import { describe, expect, it } from 'vitest';
import {
  DECK_SWIPE_THRESHOLD,
  applyBack,
  applySkip,
  buildDeckOrder,
  cardTransform,
  deckProgress,
  nextBaseline,
  reconcileSkipStack,
  swipeVerb,
  stampOpacity,
} from './dealDeckLogic';

describe('dealDeckLogic', () => {
  it('preserves prior skip-rotation order and appends newly demoted cards', () => {
    expect(buildDeckOrder(['a', 'b', 'c', 'd'], ['c', 'a', 'removed'])).toEqual(['c', 'a', 'b', 'd']);
  });

  it('rotates top card to end on skip and restores on back', () => {
    const skipped = applySkip(['a', 'b', 'c'], []);
    expect(skipped.order).toEqual(['b', 'c', 'a']);
    expect(skipped.skipStack).toEqual(['a']);

    const restored = applyBack(skipped.order, skipped.skipStack);
    expect(restored.order).toEqual(['a', 'b', 'c']);
    expect(restored.skipStack).toEqual([]);
  });

  it('treats skip on a single-card deck as a no-op', () => {
    expect(applySkip(['only'], [])).toEqual({ order: ['only'], skipStack: [] });
  });

  it('drops resolved ids from skip stack on reconcile and back', () => {
    expect(reconcileSkipStack(['a', 'b'], ['b', 'c'])).toEqual(['b']);
    expect(applyBack(['b', 'c'], ['a'])).toEqual({ order: ['b', 'c'], skipStack: [] });
  });

  it('requires strictly exceeding swipe threshold for confirm/reject', () => {
    expect(swipeVerb(DECK_SWIPE_THRESHOLD)).toBeNull();
    expect(swipeVerb(-DECK_SWIPE_THRESHOLD)).toBeNull();
    expect(swipeVerb(DECK_SWIPE_THRESHOLD + 1)).toBe('confirm');
    expect(swipeVerb(-DECK_SWIPE_THRESHOLD - 1)).toBe('reject');
  });

  it('computes clamped stamp opacity, transform, and high-water progress', () => {
    expect(stampOpacity(60, 120)).toEqual({ confirm: 0.5, reject: 0 });
    expect(stampOpacity(-240, 120)).toEqual({ confirm: 0, reject: 1 });
    expect(cardTransform(80)).toBe('translateX(80px) rotate(2deg)');
    expect(nextBaseline(3, 5)).toBe(5);
    expect(nextBaseline(5, 2)).toBe(5);
    expect(deckProgress(2, 5)).toEqual({ left: 2, percent: 60 });
  });
});
