import { afterEach, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { settingsApi, type SettingsTagsResponse } from '../../api/slice2';
import { TagsSettingsPage } from './TagsSettingsPage';

afterEach(() => vi.restoreAllMocks());

it('keeps a newly created tag visible when the initial list arrives after the save', async () => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  let finishLoad!: (response: SettingsTagsResponse) => void;
  const loading = new Promise<SettingsTagsResponse>((resolve) => {
    finishLoad = resolve;
  });
  vi.spyOn(settingsApi, 'getTags').mockReturnValue(loading);
  vi.spyOn(settingsApi, 'createTag').mockResolvedValue({
    tags: [{ id: 'tag1', name: 'Mediterranean', category: 'Cuisine', isArchived: false }],
    metadataGaps: [],
  });

  render(
    <QueryClientProvider client={client}>
      <MemoryRouter>
        <TagsSettingsPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );

  expect(await screen.findByText('Loading tags…')).toBeInTheDocument();
  fireEvent.change(screen.getByLabelText('Add tag'), { target: { value: 'Mediterranean' } });
  fireEvent.change(screen.getByLabelText('Category'), { target: { value: 'Cuisine' } });
  fireEvent.click(screen.getByRole('button', { name: 'Add tag' }));
  expect(await screen.findByLabelText('Tag name for Mediterranean')).toBeInTheDocument();

  await act(async () => finishLoad({ tags: [], metadataGaps: [] }));
  await waitFor(() => expect(client.isFetching()).toBe(0));
  expect(client.getQueryData<SettingsTagsResponse>(['settings', 'tags'])?.tags).toHaveLength(1);
  expect(screen.getByLabelText('Tag name for Mediterranean')).toHaveValue('Mediterranean');
});
