import { apiFetch } from './client';
import type { components } from './schema';
import type { QueryClient } from '@tanstack/react-query';

type Schema = components['schemas'];
export type IntakeOptions = Schema['IntakeOptions'];
export type PurchaseLine = Schema['ManualIntakeLine'];
export type Review = Schema['IntakeReviewResponse'];
export type ReviewRow = Schema['LineHydration'];
export type StagedProduct = Schema['StagedProductHydration'];

const root = '/api/v1/intake';
const session = (id: string) => root + '/sessions/' + encodeURIComponent(id);
const json = (method: string, data: unknown) => ({ method, body: JSON.stringify(data) });

export const intakeApi = {
  overview: () => apiFetch<Schema['IntakeOverviewResponse']>(root + '/overview'),
  upload(file: File | null) {
    const body = new FormData();
    if (file) body.append('receipt', file);
    return apiFetch<Schema['IntakeUploadResult']>(
      root + (file ? '/receipts' : '/receipts/sample'),
      { method: 'POST', body: file ? body : undefined },
    );
  },
  options: () => apiFetch<Schema['ManualIntakeOptions']>(root + '/manual/options'),
  log: (body: Schema['ManualIntakeRequest']) =>
    apiFetch<Schema['LoggedPurchase']>(root + '/manual', json('POST', body)),
  history: (cursor: number | string | null) =>
    apiFetch<Schema['IntakeHistoryResponse']>(
      root + '/history' + (cursor == null ? '' : '?before=' + cursor),
    ),
  detail: (id: string) => apiFetch<Schema['IntakeSessionView']>(session(id)),
  summary: (id: string) => apiFetch<Schema['IntakeSummary']>(session(id) + '/summary'),
  review: (id: string) => apiFetch<Review>(session(id) + '/review'),
  countPreview: (id: string, lineId: string, productId: string) =>
    apiFetch<Schema['CountPreview']>(
      session(id) + '/lines/' + lineId + '/count-preview?productId=' + encodeURIComponent(productId),
    ),
  flagAssociation: (id: string, lineId: string) =>
    apiFetch<void>(session(id) + '/lines/' + lineId + '/flag-association', { method: 'POST' }),
  header: (id: string, data: Schema['IntakeHeaderEdit']) =>
    apiFetch<Schema['SavedIntakeHeader']>(session(id) + '/header', json('PATCH', data)),
  save: (id: string, lineId: string, data: Schema['IntakeLineEdit']) =>
    apiFetch<Schema['SavedIntakeLine']>(session(id) + '/lines/' + lineId, json('PUT', data)),
  bulk: (id: string, lineIds: string[]) =>
    apiFetch<Schema['BulkConfirmation']>(
      session(id) + '/lines/confirm-bulk',
      json('POST', { lineIds }),
    ),
  transition: (id: string, lineId: string, action: 'dismiss' | 'restore' | 'reopen') =>
    apiFetch<Schema['IntakeLineStatus']>(session(id) + '/lines/' + lineId + '/' + action, {
      method: 'POST',
    }),
  commit: (id: string) =>
    apiFetch<Schema['IntakeSummary']>(session(id) + '/commit', { method: 'POST' }),
  discard: (id: string) => apiFetch<void>(session(id) + '/discard', { method: 'POST' }),
};

export function refreshIntake(client: QueryClient) {
  for (const key of [
    'intake',
    'today',
    'pantry',
    'catalog',
    'shell',
    'take-stock',
    'tidy-up',
    'shopping',
    'deals',
  ]) {
    void client.invalidateQueries({ queryKey: [key], refetchType: 'none' });
  }
  void client.invalidateQueries({ queryKey: ['shell', 'nav-status'] });
}
