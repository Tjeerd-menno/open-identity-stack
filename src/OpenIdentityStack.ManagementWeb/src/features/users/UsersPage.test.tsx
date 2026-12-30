import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { UsersPage } from './UsersPage';
import { Route, Routes } from 'react-router';
import { UserDetailPage } from './UserDetailPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

beforeEach(() => {
  resetApiMocks();
  mockApi.users.getUsers.mockResolvedValue(
    page([{ id: 'u1', email: 'ada@northwind.io', displayName: 'Ada Lovelace', status: 'Active', createdAt: '2026-06-01T00:00:00Z' }])
  );
});

describe('UsersPage', () => {
  it.each(['Send invitation', 'Create with a password'])('protects the %s draft until discarded', async action => {
    const user = userEvent.setup();
    renderManagementWeb(<UsersPage />, { auth: makeAuth() });
    await user.click(await screen.findByRole('button', { name: action }));
    expect(await screen.findByLabelText(/^Email/)).toHaveAttribute('type', 'email');
    const name = screen.getByLabelText(/^Full name/);
    await waitFor(() => expect(name).toHaveFocus());
    await user.type(name, 'Grace');
    await user.keyboard('{Escape}');
    const warning = await screen.findByRole('dialog', { name: /Discard .*draft/ });
    await user.click(within(warning).getByRole('button', { name: 'Cancel' }));
    expect(name).toHaveValue('Grace');
    await user.click(within(screen.getByRole('dialog', { name: /Invite user|Add user/ })).getByRole('button', { name: 'Cancel' }));
    await user.click(await screen.findByRole('button', { name: 'Discard draft' }));
    await user.click(screen.getByRole('button', { name: action }));
    expect(await screen.findByLabelText(/^Full name/)).toHaveValue('');
  });

  it('keeps focus and announces the visibility of the initial password when toggled by keyboard', async () => {
    const user = userEvent.setup();
    renderManagementWeb(<UsersPage />, { auth: makeAuth() });
    await user.click(await screen.findByRole('button', { name: 'Create with a password' }));
    const field = await screen.findByLabelText(/Initial password/);
    await user.type(field, 'draft');
    await user.tab();
    const toggle = screen.getByRole('button', { name: 'Toggle password visibility' });
    expect(toggle).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(toggle).toHaveAttribute('aria-pressed', 'true');
    expect(field).toHaveAttribute('type', 'text');
    await user.keyboard(' ');
    expect(toggle).toHaveAttribute('aria-pressed', 'false');
    expect(field).toHaveAttribute('type', 'password');
    expect(toggle).toHaveFocus();
    expect(field).toHaveValue('draft');
  });

  it('offers one page size selector for a short directory', async () => {
    renderManagementWeb(<UsersPage />, { auth: makeAuth() });
    await screen.findByText('Ada Lovelace');
    expect(screen.getAllByRole('combobox', { name: 'Rows per page' })).toHaveLength(1);
  });

  it('lets the operator cancel disabling a directory user', async () => {
    renderManagementWeb(<UsersPage />, { auth: makeAuth() });
    await userEvent.click(await screen.findByRole('button', { name: 'Row actions for ada@northwind.io' }));
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Disable user' }));
    expect(await screen.findByRole('dialog')).toHaveTextContent(/ada@northwind.io.*blocks sign-in/);
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(mockApi.users.disableUser).not.toHaveBeenCalled();
  });
  it('restores directory search and row focus after inspecting another tab', async () => {
    mockApi.users.getUser.mockResolvedValue({ id: 'u1', displayName: 'Ada Lovelace', email: 'ada@northwind.io', status: 'Active' });
    mockApi.users.getUserUpstreamIdentities.mockResolvedValue([]);
    mockApi.users.getOnboarding.mockResolvedValue({ state: 'Ready' });
    const user = userEvent.setup();
    renderManagementWeb(<Routes>
      <Route path="/users" element={<UsersPage />} />
      <Route path="/users/:userId" element={<UserDetailPage />} />
    </Routes>, { auth: makeAuth({ permissions: ['users:read'] }), initialEntries: ['/users'] });
    await user.type(await screen.findByLabelText('Search users'), 'ada');
    await waitFor(() => expect(mockApi.users.getUsers).toHaveBeenCalledWith(expect.objectContaining({ search: 'ada' })));
    await user.click(screen.getByRole('link', { name: 'Open Ada Lovelace (ada@northwind.io)' }));
    await user.click(await screen.findByRole('tab', { name: /Upstream identities/ }));
    await user.click(screen.getByRole('link', { name: 'Back to users' }));
    expect(await screen.findByLabelText('Search users')).toHaveValue('ada');
    expect(await screen.findByRole('link', { name: 'Open Ada Lovelace (ada@northwind.io)' })).toHaveFocus();
  });
  it('sends an invitation without asking for a password', async () => {
    const user = userEvent.setup();
    mockApi.users.inviteUser.mockResolvedValue({ displayName: 'Ada', state: 'Pending' });
    renderManagementWeb(<UsersPage />, { auth: makeAuth({ permissions: ['users:read', 'users:write'] }) });
    await user.click(await screen.findByRole('button', { name: 'Send invitation' }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(dialog.getByRole('button', { name: 'Close dialog' })).toBeVisible();
    expect(dialog.queryByLabelText(/password/i)).not.toBeInTheDocument();
    await user.type(dialog.getByLabelText(/full name/i), 'Ada');
    await user.type(dialog.getByLabelText(/email/i), 'ada@example.test');
    await user.click(dialog.getByRole('button', { name: 'Send invitation' }));
    await waitFor(() => expect(mockApi.users.inviteUser).toHaveBeenCalledWith({ displayName: 'Ada', email: 'ada@example.test' }));
    expect(await screen.findByText('Invitation queued for Ada')).toBeVisible();
    expect(screen.getByText(/resend from the user’s profile/)).toBeVisible();
  });

  it.each([['users:read'], ['users:write']])('hides invitation with only %s', async (permission) => {
    renderManagementWeb(<UsersPage />, { auth: makeAuth({ permissions: [permission] }) });
    await screen.findByText('Ada Lovelace');
    expect(screen.queryByRole('button', { name: 'Send invitation' })).not.toBeInTheDocument();
  });

  it('blocks deletion while quarantined evidence must be retained', async () => {
    mockApi.users.getUserUpstreamIdentities.mockResolvedValue([{ providerId: 'p1', subject: 'legacy', isQuarantined: true }]);
    const user = userEvent.setup();
    renderManagementWeb(<UsersPage />, { auth: makeAuth() });
    await screen.findByText('Ada Lovelace');
    await user.click(screen.getByRole('button', { name: 'Row actions for ada@northwind.io' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete user' }));

    expect(await screen.findByText(/quarantined identity evidence must be retained/i)).toBeInTheDocument();
    const confirm = within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete user' });
    expect(confirm).toBeDisabled();
    await user.click(confirm);
    expect(mockApi.users.deleteUser).not.toHaveBeenCalled();
  });

  it('blocks deletion if the identity retention check fails', async () => {
    mockApi.users.getUserUpstreamIdentities.mockRejectedValue(new Error('Unavailable'));
    const user = userEvent.setup();
    renderManagementWeb(<UsersPage />, { auth: makeAuth() });
    await screen.findByText('Ada Lovelace');
    await user.click(screen.getByRole('button', { name: 'Row actions for ada@northwind.io' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete user' }));

    expect(await screen.findByText(/unable to verify identity retention/i)).toBeInTheDocument();
    expect(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete user' })).toBeDisabled();
    expect(mockApi.users.deleteUser).not.toHaveBeenCalled();
  });

  it('waits for the retention check before allowing ordinary deletion', async () => {
    let resolveIdentities!: (value: []) => void;
    mockApi.users.getUserUpstreamIdentities.mockReturnValue(new Promise<[]>((resolve) => { resolveIdentities = resolve; }));
    mockApi.users.deleteUser.mockResolvedValue(undefined);
    const user = userEvent.setup();
    renderManagementWeb(<UsersPage />, { auth: makeAuth() });
    await screen.findByText('Ada Lovelace');
    await user.click(screen.getByRole('button', { name: 'Row actions for ada@northwind.io' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete user' }));
    const confirm = within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete user' });
    expect(confirm).toBeDisabled();
    resolveIdentities([]);
    await waitFor(() => expect(confirm).toBeEnabled());
    await user.click(confirm);
    await waitFor(() => expect(mockApi.users.deleteUser).toHaveBeenCalledWith('u1'));
  });

  it('renders users returned by the API', async () => {
    renderManagementWeb(<UsersPage />, { auth: makeAuth() });

    expect(await screen.findByText('Ada Lovelace')).toBeInTheDocument();
    expect(screen.getByText('ada@northwind.io')).toBeInTheDocument();
    expect(screen.getByText('Active')).toBeInTheDocument();
  });

  it('shows the Add user action for operators with write access', async () => {
    renderManagementWeb(<UsersPage />, { auth: makeAuth({ permissions: ['users:read', 'users:write'] }) });

    expect(await screen.findByText('Ada Lovelace')).toBeInTheDocument();
    const create = screen.getByRole('button', { name: 'Create with a password' });
    expect(create).toHaveAccessibleDescription('No password change required at first sign-in.');
    expect(screen.getByLabelText('Search users').compareDocumentPosition(create)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
    expect(screen.queryByText(/24 hours/)).toBeNull();
  });

  it('hides the Add user action for read-only operators', async () => {
    renderManagementWeb(<UsersPage />, { auth: makeAuth({ permissions: ['users:read'] }), initialEntries: ['/users'] });

    expect(await screen.findByText('Ada Lovelace')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Create with a password' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Row actions/ })).toBeNull();
    expect(screen.getByRole('link', { name: 'Open Ada Lovelace (ada@northwind.io)' })).toHaveAttribute('href', '/users/u1');
  });

  it('renders an error state when the request fails', async () => {
    mockApi.users.getUsers.mockRejectedValue(new Error('Boom'));
    renderManagementWeb(<UsersPage />, { auth: makeAuth() });

    expect(await screen.findByText('Boom')).toBeInTheDocument();
  });
});
