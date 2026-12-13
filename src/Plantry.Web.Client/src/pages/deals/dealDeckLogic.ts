export const DECK_SWIPE_THRESHOLD = 120;

export function buildDeckOrder(eligibleIds: readonly string[], priorOrder: readonly string[] = []): string[] {
  const eligible = new Set(eligibleIds);
  const kept = priorOrder.filter((id) => eligible.has(id));
  const keptSet = new Set(kept);
  const appended = eligibleIds.filter((id) => !keptSet.has(id));
  return [...kept, ...appended];
}

export function rotateToEnd(order: readonly string[]): string[] {
  if (order.length <= 1) return [...order];
  const [first, ...rest] = order;
  return first !== undefined ? [...rest, first] : [...order];
}

export function applySkip(
  order: readonly string[],
  skipStack: readonly string[],
): { order: string[]; skipStack: string[] } {
  if (order.length <= 1) return { order: [...order], skipStack: [...skipStack] };
  const skipped = order[0];
  if (skipped === undefined) return { order: [...order], skipStack: [...skipStack] };
  return { order: rotateToEnd(order), skipStack: [...skipStack, skipped] };
}

export function applyBack(
  order: readonly string[],
  skipStack: readonly string[],
): { order: string[]; skipStack: string[] } {
  if (skipStack.length === 0) return { order: [...order], skipStack: [...skipStack] };
  const nextStack = skipStack.slice(0, -1);
  const restored = skipStack[skipStack.length - 1];
  if (restored === undefined || !order.includes(restored)) {
    return { order: [...order], skipStack: nextStack };
  }
  const without = order.filter((id) => id !== restored);
  return { order: [restored, ...without], skipStack: nextStack };
}

export function reconcileSkipStack(skipStack: readonly string[], order: readonly string[]): string[] {
  const present = new Set(order);
  return skipStack.filter((id) => present.has(id));
}

export function swipeVerb(dx: number, threshold = DECK_SWIPE_THRESHOLD): 'confirm' | 'reject' | null {
  if (dx > threshold) return 'confirm';
  if (dx < -threshold) return 'reject';
  return null;
}

function clamp01(n: number): number {
  return Math.min(1, Math.max(0, n));
}

export function stampOpacity(dx: number, threshold = DECK_SWIPE_THRESHOLD): { confirm: number; reject: number } {
  return { confirm: clamp01(dx / threshold), reject: clamp01(-dx / threshold) };
}

export function cardTransform(dx: number, rotateDivisor = 40): string {
  return `translateX(${dx}px) rotate(${dx / rotateDivisor}deg)`;
}

export function nextBaseline(priorBase: number, deckLen: number): number {
  return Math.max(priorBase || 0, deckLen);
}

export function deckProgress(deckLen: number, baseline: number): { left: number; percent: number } {
  const percent = baseline > 0 ? Math.round(((baseline - deckLen) / baseline) * 100) : 0;
  return { left: deckLen, percent };
}
