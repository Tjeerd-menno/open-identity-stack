import { fireEvent, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { AuditPage } from './AuditPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

describe('AuditPage', () => {
  beforeEach(() => {
    resetApiMocks();
    mockApi.audit.getAuditEntries.mockResolvedValue(
      page([
        {
          id: 'a-1',
          action: 'user.disabled',
          entityType: 'User',
          entityId: 'u-123',
          userId: 'admin-1',
          timestamp: '2026-06-15T12:00:00Z',
          details: null,
          beforeState: null,
          afterState: null,
        },
      ])
    );
  });

  it('applies and clears advanced filters without refetching on each keystroke', async () => {
    renderManagementWeb(<AuditPage />, { auth: makeAuth() });

    expect(await screen.findByText('user.disabled')).toBeInTheDocument();
    expect(mockApi.audit.getAuditEntries).toHaveBeenCalledTimes(1);

    fireEvent.change(screen.getByLabelText('Action'), { target: { value: 'role.updated' } });
    fireEvent.change(screen.getByLabelText('Actor (user ID)'), { target: { value: 'admin-2' } });
    fireEvent.change(screen.getByLabelText('Entity ID'), { target: { value: 'r-9' } });
    expect(mockApi.audit.getAuditEntries).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    await waitFor(() =>
      expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(
        expect.objectContaining({ action: 'role.updated', userId: 'admin-2', entityId: 'r-9', page: 1 })
      )
    );

    fireEvent.click(screen.getByRole('button', { name: 'Clear' }));
    await waitFor(() =>
      expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(
        expect.objectContaining({ action: undefined, userId: undefined, entityId: undefined, page: 1 })
      )
    );
  });
});
