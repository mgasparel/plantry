import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { CategoriesPage } from './CategoriesPage';
import { ToastProvider } from '../../components/ui/ToastContext';
import { catalogApi } from '../../api/slice2';

describe('CategoriesPage', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  it('disables reorder buttons and shows hint when viewing sorted list', async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    vi.spyOn(catalogApi, 'listCategories').mockImplementation(async (sort) => ({
      isSorted: Boolean(sort),
      categories: [
        { id: 'c1', name: 'Dairy', defaultDueDays: 14, sortOrder: 0, isArchived: false },
        { id: 'c2', name: 'Produce', defaultDueDays: 7, sortOrder: 10, isArchived: false },
      ],
    }));

    render(
      <QueryClientProvider client={queryClient}>
        <ToastProvider>
          <MemoryRouter>
            <CategoriesPage />
          </MemoryRouter>
        </ToastProvider>
      </QueryClientProvider>,
    );

    expect(await screen.findByRole('button', { name: 'Move Produce up' })).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Sort'), { target: { value: 'name' } });

    expect(
      await screen.findByText(/Drag reordering is disabled in sorted views/i),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Move Produce up' })).not.toBeInTheDocument();
  });
});
