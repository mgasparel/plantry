import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { intakeApi } from '../../api/slice6';
import { IntakeUploadPage } from './IntakeUploadPage';

type Overview = Awaited<ReturnType<typeof intakeApi.overview>>;
const ready = { sessionId: 'fresh', status: 'Ready', parseError: null };
const photo = new File(['receipt'], 'groceries.jpg', { type: 'image/jpeg' });

async function openUpload(recentIntakes: Overview['recentIntakes'] = []) {
  vi.spyOn(intakeApi, 'overview').mockResolvedValue({
    aiAvailable: true,
    currencySymbol: '€',
    recentIntakes,
    groceriesTotal: 80,
    receiptsScanned: 3,
    itemsInPantry: 12,
    expiringSoonCount: 1,
    averageReviewTimeDisplay: '1m 20s',
  });
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/intake/upload']}>
        <Routes>
          <Route path="/intake/upload" element={<IntakeUploadPage />} />
          <Route path="/intake/review/fresh" element={<p>New review</p>} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  await screen.findByRole('heading', { name: 'Add groceries' });
}

describe('Receipt upload', () => {
  afterEach(() => {
    cleanup();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('waits for a real selection, then starts one scan and replaces the panels until review', async () => {
    let finish!: () => void;
    const upload = vi.spyOn(intakeApi, 'upload').mockImplementation(
      () =>
        new Promise((resolve) => {
          finish = () => resolve(ready);
        }),
    );
    await openUpload();
    expect(screen.getByText('No receipts yet')).toBeVisible();
    const picker = screen.getByLabelText('Receipt photo');
    const click = vi.spyOn(picker, 'click');
    fireEvent.click(screen.getByRole('button', { name: 'Upload receipt' }));
    expect(click).toHaveBeenCalledOnce();
    fireEvent.change(picker, { target: { files: [] } });
    expect(upload).not.toHaveBeenCalled();
    fireEvent.change(picker, { target: { files: [photo] } });
    expect(await screen.findByRole('status')).toHaveTextContent('Reading the receipt…');
    expect(screen.queryByText('Recent intakes')).toBeNull();
    expect(screen.queryByText('Use sample receipt')).toBeNull();
    expect(upload).toHaveBeenCalledOnce();
    expect(upload.mock.calls[0]?.[0]).toBe(photo);
    finish();
    expect(await screen.findByText('New review')).toBeVisible();
  });

  it('submits the first dropped file immediately and recovers from a validation error', async () => {
    const upload = vi
      .spyOn(intakeApi, 'upload')
      .mockRejectedValueOnce(new Error('Photo too large'))
      .mockResolvedValueOnce(ready);
    await openUpload();
    const target = screen.getByText('Drop a receipt photo to start');
    fireEvent.dragOver(target);
    fireEvent.drop(target, { dataTransfer: { files: [photo, new File([], 'other.jpg')] } });
    expect(await screen.findByRole('alert')).toHaveTextContent('Photo too large');
    expect(upload.mock.calls[0]?.[0]).toBe(photo);
    expect(screen.getByText('Cancel')).toHaveAttribute('href', '/pantry');
    fireEvent.change(screen.getByLabelText('Receipt photo'), { target: { files: [photo] } });
    expect(upload).toHaveBeenCalledOnce();
    fireEvent.submit(screen.getByText('Scan receipt').closest('form')!);
    expect(await screen.findByText('New review')).toBeVisible();
    expect(upload).toHaveBeenCalledTimes(2);
  });

  it('displays the sample failure inline and offers another photo', async () => {
    const upload = vi
      .spyOn(intakeApi, 'upload')
      .mockResolvedValue({ ...ready, status: 'Failed', parseError: 'Image is blurry' });
    await openUpload();
    fireEvent.click(screen.getByRole('button', { name: 'Use sample receipt' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Image is blurry');
    expect(upload.mock.calls[0]?.[0]).toBeNull();
    fireEvent.click(screen.getByText('Try another photo'));
    expect(screen.getByLabelText('Receipt photo')).toBeVisible();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('distinguishes committed, reviewable and failed receipts and shows the monthly totals', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 11, 14, 12));
    const createdAt = new Date(2026, 11, 14, 9).toISOString();
    const yesterday = new Date(2026, 11, 13, 23).toISOString();
    await openUpload([
      { id: 'first', createdAt: yesterday, status: 'Committed', store: 'Market', amount: 25 },
      { id: 'second', createdAt, status: 'Ready', store: 'Grocery', amount: 12 },
      { id: 'third', createdAt, status: 'Failed', store: null, amount: null },
    ]);
    expect(screen.getByText('Market')).toHaveAttribute('href', '/intake/session/first');
    expect(screen.getByText('Yesterday')).toBeVisible();
    expect(screen.getByText('€25.00')).toBeVisible();
    expect(screen.getByText('Resume')).toHaveAttribute('href', '/intake/review/second');
    expect(screen.getByText('Today · being reviewed')).toBeVisible();
    expect(screen.queryByText('€12.00')).toBeNull();
    expect(screen.getByText('Unknown store')).toBeVisible();
    expect(screen.getByText('Today · failed')).toBeVisible();
    expect(screen.getByText('View all →')).toHaveAttribute('href', '/intake/history');
    expect(screen.getByText('€80.00')).toBeVisible();
    expect(screen.getByText('1m 20s')).toBeVisible();
  });
});
