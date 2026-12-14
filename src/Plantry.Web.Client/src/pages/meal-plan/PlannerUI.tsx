import { useLayoutEffect, useRef, type ReactNode } from 'react';

import type { Week } from '../../api/slice8';
import css from './MealPlan.module.css';

const paths = {
  plate: 'M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M17 12a5 5 0 1 1-10 0 5 5 0 1 1 10 0',
  calendar:
    'M5 4h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2M16 2v4M8 2v4M3 10h18',
  layers: 'M12 2 2 7 12 12 22 7 12 2M2 17 12 22 22 17M2 12 12 17 22 12',
  dollar: 'M12 1v22M17 5H9.5a3.5 3.5 0 0 0 0 7h5a3.5 3.5 0 0 1 0 7H6',

  left: 'm15 18-6-6 6-6',
  right: 'm9 18 6-6-6-6',
  down: 'm6 9 6 6 6-6',
  close: 'M6 6l12 12M6 18 18 6',
  plus: 'M5 12h14M12 5v14',
  accept: 'm5 12 4 4L19 6',
  spark:
    'M10 15.5a2 2 0 0 0-1.5-1.44l-6.13-1.58a.5.5 0 0 1 0-.96l6.13-1.58A2 2 0 0 0 10 8.5l1.52-6.13a.5.5 0 0 1 .96 0L14.06 8.5a2 2 0 0 0 1.44 1.44l6.13 1.58a.5.5 0 0 1 0 .96l-6.13 1.58a2 2 0 0 0-1.44 1.44l-1.58 6.13a.5.5 0 0 1-.96 0z',
  shop: 'M6 2 3 6v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V6l-3-4ZM3 6h18M16 10a4 4 0 0 1-8 0',
  book: 'M5 3h12a1 1 0 0 1 1 1v14H7a2 2 0 0 0-2 2V3ZM18 18v3H7a2 2 0 0 1-2-2M9 7h5M9 10h5',
  warn: 'M12 9v4M12 17h.01M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0Z',
  clock: 'M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M12 7v5l3 2',
  repeat: 'm16 2 4 4-4 4M4 11V9a3 3 0 0 1 3-3h13M8 22l-4-4 4-4m12-1v2a3 3 0 0 1-3 3H4',
  refresh: 'M3 4v6h6M21 20v-6h-6M3 10a9 9 0 0 1 17-2M21 14a9 9 0 0 1-17 2',
  edit: 'M4 16 16 4a3 3 0 0 1 4 4L8 20l-5 1zM14 6l4 4M13 21h8',
  move: 'M12 2v20M2 12h20M9 5l3-3 3 3M9 19l3 3 3-3M5 9l-3 3 3 3m14-6 3 3-3 3',
  trash: 'M3 6h18M9 6V3h6v3M6 6l1 15h10l1-15m-8 4v7m4-7v7',
  search: 'M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0M15 15l6 6',
  cook: 'M8 6c-6 6-5 15 4 15 10 0 11-12 2-19 1 6-3 9-6 4Z',
  eat: 'M4 3v6q3 4 6 0V3M7 3v18M19 21V3q-5 3-5 11h5',
  person: 'M16 8a4 4 0 1 1-8 0 4 4 0 1 1 8 0M4 20c0-4 3.6-7 8-7s8 3 8 7',
  settings:
    'M3 6h5m4 0h9M3 18h9m4 0h5M12 6a2 2 0 1 1-4 0 2 2 0 1 1 4 0m4 12a2 2 0 1 1-4 0 2 2 0 1 1 4 0',
};
export function Icon({ name }: { name: keyof typeof paths }) {
  return (
    <svg
      className={css.icon}
      aria-hidden="true"
      width="16"
      height="16"
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.8"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      <path d={paths[name]} />
    </svg>
  );
}
export function Avatar({ member, index }: { member: Week['members'][number]; index: number }) {
  return (
    <span className={css.plAv} title={member.displayName} data-av-color={index % 8}>
      <span aria-hidden="true">{member.initials}</span>
      <span className={css.srOnly}>{member.displayName}</span>
    </span>
  );
}
// Same symbol map and fixed precision as MoneyDisplay in the server UI.
export function symbol(currency: string) {
  const code = currency.toUpperCase();
  return ['USD', 'CAD', 'AUD', 'NZD'].includes(code)
    ? '$'
    : code === 'EUR'
      ? '€'
      : code === 'GBP'
        ? '£'
        : code + ' ';
}
export function money(
  value: string | number | null | undefined,
  currency: string,
  partial = false,
) {
  return value == null ? '—' : (partial ? '~' : '') + symbol(currency) + Number(value).toFixed(2);
}
export function Pantry({ value }: { value: string | number | null | undefined }) {
  const tone =
    value == null ? undefined : Number(value) >= 80 ? 'hi' : Number(value) >= 50 ? 'mid' : 'lo';
  return (
    <span className={css.mcFulf} data-tone={tone}>
      <span className={css.fdot} />
      {value == null ? '—' : value + '%'}
    </span>
  );
}
export function PlannerDialog({
  title,
  subtitle,
  close,
  children,
  kind,
}: {
  title: string;
  subtitle?: string;
  close: () => void;
  children: ReactNode;
  kind: 'edit' | 'eat' | 'move' | 'tune';
}) {
  const ref = useRef<HTMLDialogElement>(null);
  useLayoutEffect(() => {
    const dialog = ref.current!;
    if (dialog.showModal) dialog.showModal();
    else dialog.setAttribute('open', '');
    if (kind === 'tune') {
      const anchor = dialog.previousElementSibling!;
      const position = () => {
        const bounds = anchor.getBoundingClientRect();
        dialog.style.left =
          Math.max(
            8,
            Math.min(bounds.right - dialog.offsetWidth, window.innerWidth - dialog.offsetWidth - 8),
          ) + 'px';
        dialog.style.top =
          Math.max(8, Math.min(bounds.bottom + 8, window.innerHeight - dialog.offsetHeight - 8)) +
          'px';
      };
      position();
      const observer = window.ResizeObserver && new ResizeObserver(position);
      observer?.observe(dialog);
      window.addEventListener('resize', position);
      return () => {
        observer?.disconnect();
        window.removeEventListener('resize', position);
        dialog.close?.();
      };
    }
    return () => dialog.close?.();
  }, [kind]);
  return (
    <dialog
      ref={ref}
      className={kind === 'tune' ? css.tunePop : kind === 'edit' ? css.editor : css.sheet}
      aria-label={title}
      onCancel={(e) => {
        e.preventDefault();
        close();
      }}
      onClick={(e) => {
        if (e.target !== e.currentTarget) return;
        const { left, top, right, bottom } = e.currentTarget.getBoundingClientRect();
        if (e.clientX < left || e.clientX > right || e.clientY < top || e.clientY > bottom) close();
      }}
    >
      {kind !== 'tune' && (
        <header className={css.edHead}>
          {kind === 'edit' && (
            <div className={css.ehSlot}>
              <Icon name="clock" />
            </div>
          )}
          <div>
            <h2>{title}</h2>
            {subtitle && <div className={css.ehSub}>{subtitle}</div>}
          </div>
          <span className={css.spacer} />
          <button type="button" className={css.edClose} onClick={close} aria-label="Close">
            <Icon name="close" />
          </button>
        </header>
      )}
      {children}
    </dialog>
  );
}
