import { Profiler } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { settingsApi, type SettingsCurrencyResponse } from '../../api/slice2';
import { CurrencySettingsPage } from './CurrencySettingsPage';

function settings(currency: string): SettingsCurrencyResponse {
  return { currency, options: ['USD', 'CAD', 'EUR'].map((code) => ({ code, label: code })) };
}

function pendingSettings() {
  let resolve!: (value: SettingsCurrencyResponse) => void;
  const promise = new Promise<SettingsCurrencyResponse>((done) => { resolve = done; });
  return { promise, resolve };
}

function openPage(onCommit = () => {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter>
        <Profiler id="currency" onRender={onCommit}>
          <CurrencySettingsPage />
        </Profiler>
      </MemoryRouter>
    </QueryClientProvider>,
  );
  return client;
}

describe('Household currency', () => {
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it.each(['CAD', 'USD'])('shows saved %s on the first commit with a select', async (currency) => {
    const load = pendingSettings();
    vi.spyOn(settingsApi, 'getCurrency').mockReturnValue(load.promise);
    let firstValue: string | undefined;
    // Observe the DOM at commit, before a passive effect could replace a wrong first value.
    openPage(() => {
      firstValue ??= document.querySelector('select')?.value;
    });
    expect(screen.queryByLabelText('Household currency')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    load.resolve(settings(currency));
    expect(await screen.findByLabelText('Household currency')).toHaveValue(currency);
    expect(firstValue).toBe(currency);
  });

  it('offers no fabricated value to save after a load failure', async () => {
    vi.spyOn(settingsApi, 'getCurrency').mockRejectedValue(new Error());
    openPage();
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load currency');
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  });

  it('keeps the draft through a changed refetch and failed save, then follows fresh data after retry', async () => {
    const get = vi.spyOn(settingsApi, 'getCurrency').mockResolvedValue(settings('USD'));
    const put = vi.spyOn(settingsApi, 'updateCurrency')
      .mockRejectedValueOnce(new Error())
      .mockResolvedValue(settings('CAD'));
    const client = openPage();
    const select = await screen.findByLabelText('Household currency');
    fireEvent.change(select, { target: { value: 'CAD' } });
    const changed = settings('EUR');
    changed.options[2]!.label = 'Euro';
    get.mockResolvedValue(changed);
    await act(() => client.refetchQueries());
    await screen.findByRole('option', { name: 'Euro' });
    expect(select).toHaveValue('CAD');

    const save = screen.getByRole('button', { name: 'Save' });
    fireEvent.click(save);
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not update currency');
    expect(screen.queryByText('Setting saved')).toBeNull();
    expect(select).toHaveValue('CAD');
    fireEvent.click(save);
    await screen.findByText('Setting saved');
    expect(put).toHaveBeenLastCalledWith('CAD');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(select).toHaveValue('CAD');

    get.mockResolvedValue(settings('USD'));
    await act(() => client.refetchQueries());
    await waitFor(() => expect(select).toHaveValue('USD'));
    expect(screen.queryByText('Setting saved')).toBeNull();
  });

  it('keeps the confirmed response when an earlier read finishes after saving', async () => {
    const stale = pendingSettings();
    const save = pendingSettings();
    vi.spyOn(settingsApi, 'getCurrency')
      .mockResolvedValueOnce(settings('USD'))
      .mockReturnValueOnce(stale.promise);
    vi.spyOn(settingsApi, 'updateCurrency').mockReturnValue(save.promise);
    const client = openPage();
    const select = await screen.findByLabelText('Household currency');
    fireEvent.change(select, { target: { value: 'CAD' } });
    const refetch = client.refetchQueries();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByRole('button', { name: 'Saving…' });
    expect(select).toBeDisabled();
    save.resolve(settings('CAD'));
    await screen.findByText('Setting saved');
    await act(async () => {
      stale.resolve(settings('USD'));
      await refetch;
    });
    expect(client.getQueryData(['settings', 'currency'])).toEqual(settings('CAD'));
    expect(select).toHaveValue('CAD');
    expect(select).toBeEnabled();
  });
});
