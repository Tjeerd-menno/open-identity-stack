import { fireEvent, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Link, Route, Routes, useLocation, useNavigate } from 'react-router';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { AuditPage } from './AuditPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);
vi.mock('@mantine/hooks', async importOriginal => ({
  ...await importOriginal<typeof import('@mantine/hooks')>(),
  useInViewport: () => ({ inViewport: true }),
}));

function Navigation() {
  const navigate = useNavigate();
  const { search } = useLocation();
  return <>
    <output data-testid="url">{search}</output>
    <Link to="/other">Leave</Link>
    <button onClick={() => void navigate(-1)}>Return</button>
    <Routes>
      <Route path="/audit-entries" element={<AuditPage />} />
      <Route path="/other" element={<p>Another page</p>} />
    </Routes>
  </>;
}

describe('AuditPage', () => {
  beforeEach(() => {
    resetApiMocks();
    mockApi.audit.getAuditActions.mockResolvedValue(['UserUpdated', 'ApplicationCreated']);
    mockApi.users.getUser.mockImplementation(async (id: string) => ({ displayName: id === 'admin-1' ? 'Ravi' : 'Ada' }));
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

  it('investigates the entity from an audit link and presents UTC timestamps', async () => {
    renderManagementWeb(<AuditPage />, { auth: makeAuth(), initialEntries: ['/audit-entries?action=user.disabled&entityId=u-123'] });
    expect(await screen.findByText('2026-06-15 12:00:00 UTC')).toBeVisible();
    expect(mockApi.audit.getAuditEntries).toHaveBeenCalledWith(expect.objectContaining({ action: 'user.disabled', entityId: 'u-123' }));
    expect(await screen.findByText('Ada')).toBeVisible();
    expect(mockApi.users.getUser).toHaveBeenCalledWith('u-123');
    expect(await screen.findByText('Ravi')).toBeVisible();
    expect(mockApi.users.getUser).toHaveBeenCalledWith('admin-1');
    fireEvent.click(screen.getByRole('button', { name: 'Open user disabled · User u-123 · 2026-06-15 12:00:00 UTC' }));
    expect(await screen.findByText('2026-06-15T12:00:00Z')).toBeVisible();
    expect(screen.getByText('User · Ada')).toBeVisible();
    expect(screen.getAllByText('Ravi')).toHaveLength(2);
    expect(screen.getAllByText('admin-1')).toHaveLength(2);
    expect(screen.getAllByText('user.disabled')).toHaveLength(2);
  });

  it('shows a short identifier with a resolved name but preserves the full audit ID in details', async () => {
    const entityId = '01791c86-1ff3-4099-9abc-369387163136';
    mockApi.audit.getAuditEntries.mockResolvedValue(page([{ id: 'a', action: 'UserUpdated', entityType: 'User', entityId }]));
    renderManagementWeb(<AuditPage />, { auth: makeAuth() });
    expect(await screen.findByText('…87163136')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /^Open User updated/ }));
    expect(await screen.findByRole('dialog')).toHaveTextContent(entityId);
  });

  it('skips directory lookups for audit-only operators', async () => {
    renderManagementWeb(<AuditPage />, { auth: makeAuth({ permissions: ['audit-logs:read'] }) });
    fireEvent.click(await screen.findByRole('button', { name: /^Open user disabled/ }));
    expect(await screen.findByText('2026-06-15T12:00:00Z')).toBeVisible();
    expect(mockApi.users.getUser).not.toHaveBeenCalled();
    expect(screen.getAllByText('admin-1')).toHaveLength(2);
  });

  it('filters by an actor and entity without losing other filters or publishing IDs', async () => {
    const user = userEvent.setup();
    renderManagementWeb(<Navigation />, { auth: makeAuth({ permissions: ['audit-logs:read'] }), initialEntries: ['/audit-entries?action=user.disabled'] });
    await user.click(await screen.findByText(/Advanced filters/));
    fireEvent.change(screen.getByLabelText('From (UTC)'), { target: { value: '2026-01-01' } });
    for (const field of ['actor', 'entity']) {
      await user.click(await screen.findByRole('button', { name: /^Open user disabled/ }));
      await user.click(await screen.findByRole('button', { name: 'Filter by this ' + field }));
    }
    await waitFor(() => expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(expect.objectContaining({
      action: 'user.disabled', userId: 'admin-1', entityId: 'u-123', page: 1, from: undefined,
    })));
    expect(screen.getByLabelText('From (UTC)')).toHaveValue('2026-01-01');
    expect(screen.getByTestId('url').textContent).toBe('?action=user.disabled');
    expect(mockApi.users.getUser).not.toHaveBeenCalled();
  });

  it('matches a recorded action absent from this page and submits its canonical key', async () => {
    const user = userEvent.setup();
    renderManagementWeb(<AuditPage />, { auth: makeAuth() });
    await screen.findByText('user.disabled');
    expect(mockApi.audit.getAuditActions).not.toHaveBeenCalled();
    await user.click(screen.getByText('Advanced filters'));
    const input = screen.getByLabelText('Action');
    await waitFor(() => expect(mockApi.audit.getAuditActions).toHaveBeenCalledOnce());
    expect(input).toHaveAccessibleDescription('Search recorded actions by name or key.');
    await user.type(input, 'User updated');
    await user.click(await screen.findByRole('option', { name: /User updated.*UserUpdated/ }));
    await user.click(screen.getByRole('button', { name: 'Apply' }));
    await waitFor(() => expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(expect.objectContaining({ action: 'UserUpdated' })));
  });

  it('keeps free entry available when the action list fails', async () => {
    mockApi.audit.getAuditActions.mockRejectedValue(new Error('Offline'));
    const user = userEvent.setup();
    renderManagementWeb(<AuditPage />, { auth: makeAuth() });
    await user.click(screen.getByText('Advanced filters'));
    expect(await screen.findByText(/Only this page’s suggestions/)).toBeVisible();
    await user.type(screen.getByLabelText('Action'), 'Custom.Event');
    await user.click(screen.getByRole('button', { name: 'Apply' }));
    await waitFor(() => expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(expect.objectContaining({ action: 'Custom.Event' })));
  });

  it('clears applied search and an unapplied advanced draft together', async () => {
    const user = userEvent.setup();
    renderManagementWeb(<AuditPage />, { auth: makeAuth() });
    await user.type(screen.getByLabelText('Search entries'), 'Morgan');
    await waitFor(() => expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(expect.objectContaining({ search: 'Morgan' })));
    await user.click(screen.getByText('Advanced filters'));
    const from = screen.getByLabelText('From (UTC)');
    fireEvent.change(from, { target: { value: '2026-01-01' } });
    expect(screen.getByText(/Changes not applied/)).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Clear all' }));
    expect(from).toHaveValue('');
    expect(screen.queryByText(/Changes not applied/)).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Apply' }));
    expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(expect.objectContaining({ from: undefined, search: undefined }));
  });

  it('rejects reversed dates, offers recorded actions and keeps focus for refinement', async () => {
    const user = userEvent.setup();
    renderManagementWeb(<AuditPage />, { auth: makeAuth() });
    await screen.findByText('user.disabled');
    const summary = screen.getByText('Advanced filters');
    await user.click(summary);
    fireEvent.change(screen.getByLabelText('From (UTC)'), { target: { value: '2026-03-29' } });
    const to = screen.getByLabelText('To (UTC)');
    fireEvent.change(to, { target: { value: '2026-03-20' } });
    expect(to).toHaveAccessibleDescription('Choose the start date or a later date.');
    const apply = screen.getByRole('button', { name: 'Apply' });
    expect(apply).toBeDisabled();
    expect(mockApi.audit.getAuditEntries).toHaveBeenCalledOnce();
    fireEvent.change(to, { target: { value: '2026-03-29' } });
    await user.click(screen.getByLabelText('Action'));
    await user.click(await screen.findByRole('option', { name: /user disabled.*user\.disabled/ }));
    await user.click(apply);
    await waitFor(() => expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(
      expect.objectContaining({ action: 'user.disabled', from: '2026-03-29T00:00:00Z' })
    ));
    expect(summary.closest('details')).toHaveAttribute('open');
    expect(apply).toHaveFocus();
  });

  it('restores investigation state on browser Back without publishing search or personal filters', async () => {
    mockApi.audit.getAuditEntries.mockResolvedValue(page([{ id: 'a', action: 'Role.Created', entityType: 'Session', entityId: 's1' }],
      { totalPages: 2, totalCount: 34 }));
    renderManagementWeb(<Navigation />, { auth: makeAuth(), initialEntries: ['/audit-entries?action=Role.Created'] });
    fireEvent.change(await screen.findByLabelText('Search entries'), { target: { value: 'private' } });
    await waitFor(() => expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(expect.objectContaining({ search: 'private' })));
    fireEvent.click(screen.getByText(/Advanced filters/));
    fireEvent.change(screen.getByLabelText('Actor (user ID)'), { target: { value: 'admin' } });
    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    fireEvent.click(await screen.findByText('2'));
    await screen.findByText(/26–34 of 34/);
    fireEvent.click(screen.getByText('Leave'));
    await screen.findByText('Another page');
    fireEvent.click(screen.getByText('Return'));
    expect(await screen.findByLabelText('Search entries')).toHaveValue('private');
    expect(screen.getByTestId('url').textContent).toBe('?action=Role.Created');
    expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(expect.objectContaining({
      page: 2, userId: 'admin', search: 'private', action: 'Role.Created',
    }));
  });

  it('applies and clears advanced filters without refetching on each keystroke', async () => {
    renderManagementWeb(<AuditPage />, { auth: makeAuth() });

    expect(await screen.findByText('user.disabled')).toBeInTheDocument();
    expect(mockApi.audit.getAuditEntries).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByText('Advanced filters'));
    fireEvent.change(screen.getByLabelText('From (UTC)'), { target: { value: '2026-06-15' } });
    fireEvent.change(screen.getByLabelText('To (UTC)'), { target: { value: '2026-06-16' } });
    fireEvent.change(screen.getByLabelText('Action'), { target: { value: 'role.updated' } });
    fireEvent.change(screen.getByLabelText('Actor (user ID)'), { target: { value: 'admin-2' } });
    fireEvent.change(screen.getByLabelText('Entity ID'), { target: { value: 'r-9' } });
    expect(mockApi.audit.getAuditEntries).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByRole('button', { name: 'Apply' }));
    await waitFor(() =>
      expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(
        expect.objectContaining({ action: 'role.updated', userId: 'admin-2', entityId: 'r-9', page: 1,
          from: '2026-06-15T00:00:00Z', to: '2026-06-16T23:59:59.9999999Z' })
      )
    );

    fireEvent.click(screen.getByRole('button', { name: 'Clear all' }));
    expect(screen.getByRole('combobox', { name: 'Action' })).toHaveValue('');
    await waitFor(() =>
      expect(mockApi.audit.getAuditEntries).toHaveBeenLastCalledWith(
        expect.objectContaining({ action: undefined, userId: undefined, entityId: undefined, page: 1 })
      )
    );
  });
});
