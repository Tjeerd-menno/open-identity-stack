import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Route, Routes } from 'react-router';
import { ApprovalContext } from '@/components/approval-context';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, mockTwoRolePages, page, resetApiMocks } from '@/test/mock-api';
import { UserDetailPage } from './UserDetailPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

beforeEach(() => {
  resetApiMocks();
  mockApi.users.getUser.mockResolvedValue({
    id: 'u1',
    email: 'ada@northwind.io',
    displayName: 'Ada Lovelace',
    status: 'Active',
    createdAt: '2026-06-01T00:00:00Z',
    mfaEnabled: false,
    lastLoginAt: null,
    modifiedAt: null,
    profile: {},
  });
  mockApi.users.getOnboarding.mockResolvedValue({ id: 'u1', displayName: 'Ada', state: 'No pending invitation', expiresAt: null });
  mockApi.users.getUserRoles.mockResolvedValue([]);
  mockApi.users.getUserGroups.mockResolvedValue([]);
  mockApi.users.getUserUpstreamIdentities.mockResolvedValue([]);
  mockApi.roles.getRoles.mockResolvedValue(page([]));
  mockApi.providers.getProviders.mockResolvedValue([]);
});

function renderDetail(auth = makeAuth(), path = '/users/u1') {
  return renderManagementWeb(
    <Routes>
      <Route path="/users/:userId" element={<UserDetailPage />} />
    </Routes>,
    { auth, initialEntries: [path] }
  );
}

describe('UserDetailPage', () => {
  it.each(['roles', 'groups'])('explains unavailable %s links without loading restricted data', async tab => {
    renderDetail(makeAuth({ permissions: ['users:read'] }), '/users/u1?tab=' + tab);
    expect(await screen.findByRole('alert')).toHaveTextContent(`Ask an administrator for ${tab}:read`);
    expect(screen.getByRole('tab', { name: 'Profile' })).toHaveAttribute('aria-selected', 'true');
    expect(mockApi.users.getUserRoles).not.toHaveBeenCalled();
    expect(mockApi.users.getUserGroups).not.toHaveBeenCalled();
  });

  it('folds account interventions on a phone while leaving identity and roles in view', async () => {
    const original = window.matchMedia;
    window.matchMedia = query => ({ ...original(query), matches: query.includes('max-width') });
    try {
      renderDetail(makeAuth(), '/users/u1?tab=roles');
      const actions = await screen.findByText('Account actions');
      expect(screen.getByRole('heading', { name: 'Ada Lovelace' })).toBeVisible();
      expect(screen.getByText('Active')).toBeVisible();
      expect(await screen.findByText('Assigned roles')).toBeVisible();
      expect(screen.getByText('Reset password')).not.toBeVisible();
      await userEvent.click(actions);
      expect(screen.getByRole('button', { name: 'Reset password' })).toBeVisible();
      expect(screen.getByRole('button', { name: 'Disable user' })).toBeVisible();
    } finally {
      window.matchMedia = original;
    }
  });

  it('refreshes the affected user after a successful password reset', async () => {
    const user = userEvent.setup();
    mockApi.users.resetUserPassword.mockResolvedValue(undefined);
    renderDetail();
    await user.click(await screen.findByText('Account actions'));
    await user.click(screen.getByRole('button', { name: 'Reset password' }));
    const dialog = within(await screen.findByRole('dialog'));
    await user.type(dialog.getByLabelText(/New temporary password/), crypto.randomUUID());
    await user.click(dialog.getByRole('button', { name: 'Reset password' }));
    await waitFor(() => expect(mockApi.users.getUser).toHaveBeenCalledTimes(2));
    expect(mockApi.users.getUserRoles).toHaveBeenCalledTimes(1);
  });

  it('focuses the exact temporary grant from a health report link, with read-only access', async () => {
    const assignedUntil = new Date(Date.now() + 900000).toISOString();
    mockApi.users.getUserRoles.mockResolvedValue([
      { id: 'ops-backup', name: 'ops-backup', displayName: 'Operations', assignedUntil },
      { id: 'ops', name: 'ops', displayName: 'Operations', assignedUntil },
    ]);
    renderDetail(makeAuth({ permissions: ['users:read', 'roles:read'] }), `/users/u1?tab=roles&roleId=ops&expectedExpiry=${assignedUntil}`);
    await screen.findByText('Health alert');
    expect(document.activeElement).toHaveTextContent('Operations (ops)');
    expect(document.activeElement).not.toHaveTextContent('ops-backup');
    expect(mockApi.roles.getRoles).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: /Remove/ })).toBeNull();
  });

  it('stops highlighting the reported role at expiry before its next server refresh', async () => {
    const now = Date.now();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(now);
    const assignedUntil = new Date(now + 150).toISOString();
    mockApi.users.getUserRoles.mockResolvedValue([{ id: 'ops', name: 'ops', displayName: 'Operations', assignedUntil }]);
    renderDetail(makeAuth({ permissions: ['users:read', 'roles:read'] }), `/users/u1?tab=roles&roleId=ops&expectedExpiry=${assignedUntil}`);
    await screen.findByText('Health alert');
    clock.mockReturnValue(now + 150);
    expect(await screen.findByText('Temporary grant changed or expired')).toBeVisible();
    expect(screen.queryByText('Health alert')).toBeNull();
  });

  it.each([
    { state: 'missing', roles: [] },
    { state: 'permanent', roles: [{ id: 'ops', name: 'ops', displayName: 'Operations' }] },
    { state: 'renewed', roles: [{ id: 'ops', name: 'ops', displayName: 'Operations', assignedUntil: new Date(Date.now() + 900000).toISOString() }] },
  ])('identifies a $state grant before the assignment form', async ({ roles }) => {
    mockApi.users.getUserRoles.mockResolvedValue(roles);
    renderDetail(makeAuth(), '/users/u1?tab=roles&roleId=ops&expectedExpiry=2099-12-30T00:00:00Z');
    await screen.findByText('Temporary grant changed or expired');
    expect(document.activeElement).toHaveTextContent('Temporary grant changed or expired');
    expect(screen.queryByText('Health alert')).toBeNull();
  });

  it('does not disclose grant details or load the catalog without role read access', async () => {
    renderDetail(makeAuth({ permissions: ['users:read', 'roles:assign'] }), '/users/u1?tab=roles&roleId=ops&expectedExpiry=2099-12-30T00:00:00Z');
    await screen.findByLabelText('Display name');
    expect(screen.queryByRole('tab', { name: /Roles/ })).toBeNull();
    expect(screen.queryByText('Temporary grant changed or expired')).toBeNull();
    expect(mockApi.users.getUserRoles).not.toHaveBeenCalled();
    expect(mockApi.roles.getRoles).not.toHaveBeenCalled();
    expect(mockApi.roles.getPlatformPermissionCatalog).not.toHaveBeenCalled();
  });

  it('inspects the selected role only and calls out unrestricted access before choosing a duration', async () => {
    const user = userEvent.setup();
    mockApi.roles.getRoles.mockResolvedValue(page([
      { id: 'ops', name: 'ops', displayName: 'Operations', isActive: true, permissions: ['users:read', 'extra:read'] },
      { id: 'admin', name: 'admin', displayName: 'Operations', isActive: true, permissions: ['*'] },
    ]));
    mockApi.roles.getPlatformPermissionCatalog.mockResolvedValue({ items: [{ permission: 'users:read', displayName: 'Read users' }] });
    renderDetail(makeAuth(), '/users/u1?tab=roles');
    const role = await screen.findByPlaceholderText('Select a role');
    await user.click(role);
    await user.click(await screen.findByRole('option', { name: 'Operations (ops)' }));
    expect(mockApi.roles.getPlatformPermissionCatalog).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Inspect role permissions' }));
    expect(await screen.findByText('Read users')).toBeVisible();
    expect(screen.getByText('extra:read')).toBeVisible();
    await user.click(role);
    await user.click(await screen.findByRole('option', { name: 'Operations (admin)' }));
    expect(screen.getByText(/Unrestricted access includes/)).toBeVisible();
    expect(screen.queryByText('extra:read')).toBeNull();
    expect(screen.getByRole('button', { name: 'Inspect role permissions' })).toHaveAttribute('aria-expanded', 'false');
  });

  it('warns before entering a reason when approval will expire and keeps the draft on cancellation', async () => {
    const user = userEvent.setup();
    const approval = { controls: null, register: vi.fn(), authenticatedAt: Date.now() / 1000 - 255, reauthenticate: vi.fn() };
    mockApi.roles.getRoles.mockResolvedValue(page([{ id: 'ops', displayName: 'Operations', isActive: true, permissions: [] }]));
    renderManagementWeb(<ApprovalContext.Provider value={approval}>
      <Routes><Route path="/users/:userId" element={<UserDetailPage />} /></Routes>
    </ApprovalContext.Provider>, { auth: makeAuth(), initialEntries: ['/users/u1?tab=roles'] });
    const picker = await screen.findByPlaceholderText('Select a role');
    expect(screen.getByRole('button', { name: 'Sign in again' })).toHaveAccessibleDescription(/Less than a minute/);
    await user.click(picker);
    await user.click(await screen.findByRole('option', { name: 'Operations' }));
    await user.click(screen.getByRole('combobox', { name: 'Access duration' }));
    await user.click(await screen.findByRole('option', { name: '15 minutes' }));
    const reason = screen.getByLabelText(/Reason for access/);
    const warning = screen.getByText(/Signing in clears your selections and reason/);
    expect(warning.compareDocumentPosition(reason) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    await user.type(reason, 'INC-42');
    await user.click(screen.getByRole('button', { name: 'Sign in again' }));
    expect(screen.getByRole('button', { name: 'Continue to sign-in' })).toHaveAccessibleDescription(/role, duration and reason/);
    await user.click(screen.getByRole('button', { name: 'Keep editing' }));
    expect(reason).toHaveValue('INC-42');
    expect(approval.reauthenticate).not.toHaveBeenCalled();
    expect(mockApi.users.assignTemporaryRole).not.toHaveBeenCalled();
  });

  it('asks for fresh sign-in before collecting a reason and returns focus on cancellation', async () => {
    const user = userEvent.setup();
    const approval = { controls: null, register: vi.fn(), authenticatedAt: Date.now() / 1000 - 301, reauthenticate: vi.fn() };
    mockApi.roles.getRoles.mockResolvedValue(page([
      { id: 'ops', name: 'ops', displayName: 'Operations', isActive: true, permissions: [] },
      { id: 'backup', name: 'ops-backup', displayName: 'Operations', isActive: true, permissions: [] },
      { id: 'admin', displayName: 'Administrator', isActive: true, permissions: ['*'] },
    ]));
    renderManagementWeb(<ApprovalContext.Provider value={approval}>
      <Routes><Route path="/users/:userId" element={<UserDetailPage />} /></Routes>
    </ApprovalContext.Provider>, { auth: makeAuth(), initialEntries: ['/users/u1?tab=roles'] });
    const role = await screen.findByPlaceholderText('Select a role');
    const earlySignIn = screen.getByRole('button', { name: 'Sign in again' });
    expect(earlySignIn).toHaveAccessibleDescription(/temporary or unrestricted access/);
    expect(earlySignIn.compareDocumentPosition(role) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    await user.click(role);
    expect(await screen.findByRole('option', { name: 'Operations (ops-backup)' })).toBeVisible();
    await user.click(screen.getByRole('option', { name: 'Operations (ops)' }));
    const duration = screen.getByRole('combobox', { name: 'Access duration' });
    expect(earlySignIn).toBeVisible();
    await user.click(duration);
    await user.click(await screen.findByRole('option', { name: '15 minutes' }));
    expect(screen.getByText(/Grant Operations \(ops\) to/)).toHaveTextContent('Ada Lovelace (ada@northwind.io)');
    expect(screen.queryByLabelText(/Reason for access/)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Grant temporary access' })).not.toBeInTheDocument();
    const signIn = screen.getByRole('button', { name: 'Sign in again' });
    await user.click(signIn);
    expect(screen.getByRole('button', { name: 'Keep editing' })).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(signIn).toHaveFocus();
    expect(approval.reauthenticate).not.toHaveBeenCalled();
    await user.click(duration);
    expect(await screen.findByText('Temporary')).toBeVisible();
    expect(screen.getByText('No expiry')).toBeVisible();
    expect(screen.getAllByRole('option')[0]).toHaveTextContent('5 minutes');
    await user.click(await screen.findByRole('option', { name: 'Permanent' }));
    expect(screen.getByRole('button', { name: 'Grant permanent access' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Grant permanent access' })).toHaveAccessibleDescription(/will not expire automatically/);
    expect(screen.queryByRole('button', { name: 'Sign in again' })).not.toBeInTheDocument();
    await user.click(role);
    await user.click(await screen.findByRole('option', { name: 'Administrator' }));
    await user.click(duration);
    await user.click(await screen.findByRole('option', { name: 'Permanent' }));
    expect(screen.queryByRole('button', { name: 'Grant permanent access' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign in again' })).toBeVisible();
  });

  it('protects role and profile drafts with one warning when leaving the user', async () => {
    const user = userEvent.setup();
    mockApi.roles.getRoles.mockResolvedValue(page([{ id: 'ops', displayName: 'Operations', isActive: true, permissions: [] }]));
    renderDetail();
    await user.type(await screen.findByLabelText('Display name'), ' Jr');
    await user.click(screen.getByRole('tab', { name: /Roles/ }));
    await user.click(await screen.findByPlaceholderText('Select a role'));
    await user.click(await screen.findByRole('option', { name: 'Operations' }));
    await user.click(screen.getByRole('combobox', { name: 'Access duration' }));
    await user.click(await screen.findByRole('option', { name: '15 minutes' }));
    await user.type(screen.getByLabelText(/Reason for access/), 'INC-42');
    expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
    await user.click(screen.getByRole('link', { name: 'Back to users' }));
    const warning = await screen.findByRole('dialog');
    expect(warning).toHaveAccessibleName('Discard unsaved profile and role grant changes?');
    await user.click(within(warning).getByRole('button', { name: 'Cancel' }));
    expect(screen.getByLabelText(/Reason for access/)).toHaveValue('INC-42');
    await user.click(screen.getByRole('tab', { name: 'Profile' }));
    expect(screen.getByLabelText('Display name')).toHaveValue('Ada Lovelace Jr');
  });

  it('reviews the account and assigned role before submitting removal', async () => {
    mockApi.users.getUserRoles.mockResolvedValue([{ id: 'ops', name: 'ops', displayName: 'Operations' }]);
    renderDetail(makeAuth(), '/users/u1?tab=roles');
    const remove = await screen.findByRole('button', { name: 'Remove Operations (ops)' });
    await userEvent.click(remove);
    expect(await screen.findByRole('dialog')).toHaveTextContent(/Operations \(ops\).*Ada Lovelace.*ada@northwind.io.*lose access/);
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(mockApi.users.unassignUserRole).not.toHaveBeenCalled();
    await userEvent.click(remove);
    await userEvent.click(screen.getByRole('button', { name: 'Remove role' }));
    await waitFor(() => expect(mockApi.users.unassignUserRole).toHaveBeenCalledWith('u1', 'ops'));
  });

  it('keeps an edited profile while inspecting user access', async () => {
    renderDetail();
    await userEvent.type(await screen.findByLabelText('Display name'), ' Jr');
    await userEvent.click(screen.getByRole('tab', { name: /Roles/ }));
    await userEvent.click(screen.getByRole('tab', { name: 'Profile' }));
    await userEvent.click(screen.getByRole('link', { name: 'Back to users' }));
    const warning = await screen.findByRole('dialog');
    expect(warning).toHaveAccessibleName('Discard unsaved profile changes?');
    await userEvent.click(within(warning).getByRole('button', { name: 'Cancel' }));
    expect(screen.getByLabelText('Display name')).toHaveValue('Ada Lovelace Jr');
    expect(screen.getByRole('button', { name: 'Save changes' })).toBeEnabled();
  });

  it('names the user and consequences before requiring a password change', async () => {
    renderDetail();
    await userEvent.click(await screen.findByText('Account actions'));
    await userEvent.click(await screen.findByRole('button', { name: /End sessions and require/ }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent(/ends all active sessions for Ada Lovelace.*ada@northwind.io.*next sign-in/);
    expect(mockApi.users.requirePasswordChange).not.toHaveBeenCalled();
    await userEvent.click(within(dialog).getByRole('button', { name: 'End sessions' }));
    await waitFor(() => expect(mockApi.users.requirePasswordChange).toHaveBeenCalledWith('u1'));
  });
  it('confirms the named user and session impact before disabling', async () => {
    mockApi.users.disableUser.mockResolvedValue({});
    renderDetail();
    await userEvent.click(await screen.findByText('Account actions'));
    await userEvent.click(await screen.findByRole('button', { name: 'Disable user' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent(/Ada Lovelace.*ada@northwind.io.*revokes all active sessions/);
    expect(mockApi.users.disableUser).not.toHaveBeenCalled();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Disable user' }));
    await waitFor(() => expect(mockApi.users.disableUser).toHaveBeenCalledWith('u1', expect.anything()));
  });
  it('restores the requested tab and distinguishes failed access reads from empty lists', async () => {
    mockApi.users.getUserRoles.mockRejectedValueOnce(new Error('Roles offline'));
    mockApi.users.getUserGroups.mockRejectedValueOnce(new Error('Groups offline'));
    mockApi.users.getUserUpstreamIdentities.mockRejectedValueOnce(new Error('Identities offline'));
    renderDetail(makeAuth(), '/users/u1?tab=roles');
    expect(await screen.findByText('Roles unavailable')).toBeVisible();
    expect(screen.queryByText('No roles assigned.')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Access duration')).not.toBeInTheDocument();
    expect(screen.getAllByRole('tab', { name: /unavailable/ })).toHaveLength(3);
    await userEvent.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('No roles assigned.')).toBeVisible();
  });

  it('gates invite control independently of password reset permission', async () => {
    mockApi.users.getOnboarding.mockResolvedValue({ id: 'u1', displayName: 'Ada', state: 'Pending', expiresAt: '2027-01-02T03:04:00Z' });
    renderDetail(makeAuth({ permissions: ['users:read', 'users:reset-password'] }));
    expect(await screen.findByText(/Sign-in setup · Pending/)).toBeInTheDocument();
    await userEvent.click(screen.getByText('Account actions'));
    expect(screen.queryByRole('button', { name: /resend invitation/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /cancel invitation/i })).not.toBeInTheDocument();
  });

  it('gates mandatory password change separately from write access', async () => {
    renderDetail(makeAuth({ permissions: ['users:read', 'users:write'] }));
    await screen.findByText(/Sign-in setup/);
    await userEvent.click(screen.getByText('Account actions'));
    expect(screen.queryByRole('button', { name: /require password change/i })).not.toBeInTheDocument();
  });
  it('requires an audit reason for temporary access and shows the granted expiry', async () => {
    const user = userEvent.setup();
    const role = { id: 'ops', name: 'ops', displayName: 'Operations', isSystemRole: false, isActive: true, permissions: [] };
    mockApi.roles.getRoles.mockResolvedValue(page([role]));
    mockApi.users.assignTemporaryRole.mockImplementation(async () => {
      mockApi.users.getUserRoles.mockResolvedValue([{ ...role, assignedUntil: new Date(Date.now() + 900000).toISOString() }]);
    });
    renderDetail();
    await user.click(await screen.findByRole('tab', { name: /roles/i }));
    await user.type(await screen.findByPlaceholderText('Select a role'), 'Operations');
    await user.click(await screen.findByRole('option', { name: 'Operations (ops)' }));
    await user.click(screen.getByRole('combobox', { name: 'Access duration' }));
    await user.click(await screen.findByRole('option', { name: '15 minutes' }));
    const grant = screen.getByRole('button', { name: 'Grant temporary access' });
    expect(grant).toHaveAccessibleDescription(/Operations \(ops\).*Ada Lovelace/);
    expect(grant).toBeDisabled();
    await user.type(screen.getByLabelText(/Reason for access/), ' INC-42 ');
    const picker = screen.getByPlaceholderText('Select a role');
    await user.clear(picker);
    await user.type(picker, 'No such role');
    expect(grant).toBeDisabled();
    await user.tab();
    expect(grant).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Keep current role' }));
    expect(grant).toBeEnabled();
    expect(picker).toHaveValue('Operations (ops)');
    await user.click(screen.getByRole('tab', { name: 'Profile' }));
    await user.click(screen.getByRole('tab', { name: /Roles/ }));
    expect(await screen.findByLabelText(/Reason for access/)).toHaveValue(' INC-42 ');
    await user.click(screen.getByRole('button', { name: 'Grant temporary access' }));
    expect(await screen.findByText(/Temporary · expires/)).toBeInTheDocument();
    expect((await screen.findByText(/Role assigned · Operations/)).closest('[role=status]')).toHaveTextContent(/Operations \(ops\) for Ada Lovelace \(ada@northwind.io\).*Expires/);
    expect(await screen.findByText('All active roles are assigned.')).toBeVisible();
    expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
    expect(screen.queryByLabelText('Access duration')).toBeNull();
    expect(mockApi.users.assignTemporaryRole).toHaveBeenCalledWith('u1', 'ops', 15, 'INC-42',
      { role: 'Operations (ops)', user: 'Ada Lovelace (ada@northwind.io)' });
    expect(mockApi.users.assignUserRole).not.toHaveBeenCalled();
  });

  it('warns when the saved grant cannot be verified and retries the read without resubmitting', async () => {
    const user = userEvent.setup();
    const role = { id: 'ops', name: 'ops', displayName: 'Operations', isActive: true, permissions: [] };
    mockApi.roles.getRoles.mockResolvedValue(page([role]));
    mockApi.users.assignTemporaryRole.mockImplementation(async () => {
      mockApi.users.getUserRoles.mockRejectedValueOnce(new Error('Offline'))
        .mockResolvedValue([{ ...role, assignedUntil: new Date(Date.now() + 900000).toISOString() }]);
    });
    renderDetail(makeAuth(), '/users/u1?tab=roles');
    await user.click(await screen.findByPlaceholderText('Select a role'));
    await user.click(await screen.findByRole('option', { name: 'Operations (ops)' }));
    await user.click(screen.getByRole('combobox', { name: 'Access duration' }));
    await user.click(await screen.findByRole('option', { name: '15 minutes' }));
    await user.type(screen.getByLabelText(/Reason for access/), 'INC-42');
    await user.click(screen.getByRole('button', { name: 'Grant temporary access' }));
    expect(await screen.findByText(/Could not verify the expiry/)).toHaveTextContent(/Operations.*ada@northwind.io/);
    await user.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText(/Role assigned · Operations/)).toBeVisible();
    expect(mockApi.users.assignTemporaryRole).toHaveBeenCalledOnce();
  });

  it('assigns a role beyond the first page of available roles', async () => {
    const user = userEvent.setup();
    mockTwoRolePages();
    mockApi.users.assignUserRole.mockResolvedValue(undefined);
    renderDetail();

    await user.click(await screen.findByRole('tab', { name: /roles/i }));
    await user.type(await screen.findByPlaceholderText('Select a role'), 'Role 100');
    await user.click(await screen.findByRole('option', { name: 'Role 100 (role-100)' }));
    expect(screen.getByRole('button', { name: 'Grant access' })).toBeDisabled();
    await user.click(screen.getByRole('combobox', { name: 'Access duration' }));
    await user.click(await screen.findByRole('option', { name: 'Permanent' }));
    await user.click(screen.getByRole('button', { name: 'Grant permanent access' }));

    await waitFor(() => expect(mockApi.users.assignUserRole).toHaveBeenCalledWith('u1', 'role-100',
      { role: 'Role 100 (role-100)', user: 'Ada Lovelace (ada@northwind.io)' }));
    expect(await screen.findByText(/Could not verify permanent access/)).toBeVisible();
    mockApi.users.getUserRoles.mockResolvedValue([{ id: 'role-100', name: 'role-100', displayName: 'Role 100' }]);
    await user.click(screen.getByRole('button', { name: 'Check assigned roles' }));
    expect(await screen.findByText('Permanent access')).toHaveTextContent(/Role 100 \(role-100\) for Ada Lovelace/);
    expect(mockApi.users.assignUserRole).toHaveBeenCalledOnce();
  });

  it.each([
    { name: 'unrestricted', permissions: ['*'], canReadProviders: true },
    { name: 'provider read', permissions: ['users:read', 'providers:read'], canReadProviders: true },
    { name: 'user write', permissions: ['users:read', 'users:write'], canReadProviders: false },
  ])('shows the permitted account linking steps to a $name operator', async ({ permissions, canReadProviders }) => {
    const user = userEvent.setup();
    renderDetail(makeAuth({ permissions }));

    await user.click(await screen.findByRole('tab', { name: /upstream identities/i }));

    expect(screen.queryByRole('button', { name: /^link$/i })).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/^provider(?: id)?$/i)).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/^subject$/i)).not.toBeInTheDocument();
    expect(screen.getByText(/Only the account holder.*My Account → Connected identities/)).toBeVisible();
    const link = screen.queryByRole('link', { name: 'Identity providers' });
    if (canReadProviders) expect(link).toHaveAttribute('href', '/providers');
    else expect(link).toBeNull();
    expect(!!screen.queryByText(/Copy connection link/)).toBe(canReadProviders);
    expect(mockApi.providers.getProviders).not.toHaveBeenCalled();
  });

  it('retains linked identities and allows authorized unlinking', async () => {
    const user = userEvent.setup();
    mockApi.users.getUserUpstreamIdentities.mockResolvedValue([
      { providerId: 'p1', providerName: 'Example provider', subjectId: 'existing-subject', associationEvidence: 'NewAccountProvisioning', isQuarantined: false },
    ]);
    mockApi.users.unlinkUserUpstreamIdentity.mockResolvedValue(undefined);
    renderDetail(makeAuth({ permissions: ['users:read', 'users:write'] }));

    await user.click(await screen.findByRole('tab', { name: /upstream identities/i }));
    expect(await screen.findByText('existing-subject')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Unlink Example provider' }));
    expect(mockApi.users.unlinkUserUpstreamIdentity).not.toHaveBeenCalled();
    expect(await screen.findByRole('dialog')).toHaveTextContent(/ada@northwind.io.*Example provider/);
    await user.click(screen.getByRole('button', { name: 'Unlink identity' }));

    await waitFor(() => expect(mockApi.users.unlinkUserUpstreamIdentity).toHaveBeenCalledWith('u1', 'p1'));
  });

  it('keeps quarantined evidence visible without offering unlink or trust controls', async () => {
    mockApi.users.getUserUpstreamIdentities.mockResolvedValue([{ providerId: 'p1', providerName: 'Legacy provider', subjectId: 'legacy', associationEvidence: 'Unknown', isQuarantined: true }]);
    renderDetail();
    await screen.findByRole('heading', { name: 'Ada Lovelace' });
    await userEvent.click(screen.getByRole('tab', { name: /upstream identities/i }));
    expect(await screen.findByText('Quarantined — authentication and migration blocked')).toBeInTheDocument();
    expect(screen.getByText('Evidence: Unknown')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Unlink Legacy provider' })).not.toBeInTheDocument();
  });
  it('renders the user header and profile fields', async () => {
    renderDetail();

    expect(await screen.findByRole('heading', { name: 'Ada Lovelace' })).toBeInTheDocument();
    expect(screen.getAllByText('ada@northwind.io').length).toBeGreaterThan(0);
    expect(screen.getByRole('tab', { name: /profile/i })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /roles/i })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /upstream identities/i })).toBeInTheDocument();
  });

  it('distinguishes email evidence from providers that share an issuer', async () => {
    mockApi.users.getUser.mockResolvedValue({
      id: 'u1',
      email: 'ada@northwind.io',
      displayName: 'Ada Lovelace',
      status: 'Active',
      createdAt: '2026-06-01T00:00:00Z',
      mfaEnabled: false,
      lastLoginAt: null,
      modifiedAt: null,
      profile: {},
      emailVerified: true,
      emailVerificationEvidence: [
        { email: 'ada@northwind.io', providerId: 'provider-one', issuer: 'https://issuer.example', verifiedAt: '2026-06-02T00:00:00Z', withdrawnAt: null },
        { email: 'ada@northwind.io', providerId: 'provider-two', issuer: 'https://issuer.example', verifiedAt: '2026-06-03T00:00:00Z', withdrawnAt: null },
      ],
    });

    renderDetail();

    expect(await screen.findByText(/provider-one/)).toBeInTheDocument();
    expect(screen.getByText(/provider-two/)).toBeInTheDocument();
  });

  it('offers reset and disable actions gated on their granular permissions', async () => {
    renderDetail(makeAuth({ permissions: ['users:read', 'users:reset-password', 'users:disable'] }));

    expect(await screen.findByRole('button', { name: /reset password/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /disable user/i })).toBeInTheDocument();
  });

  it('does not show reset/disable to a write-only operator lacking the granular grants', async () => {
    renderDetail(makeAuth({ permissions: ['users:read', 'users:write'] }));

    expect(await screen.findByRole('heading', { name: 'Ada Lovelace' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /reset password/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /disable user/i })).not.toBeInTheDocument();
  });

  it('hides write actions for read-only operators', async () => {
    renderDetail(makeAuth({ permissions: ['users:read'] }));

    expect(await screen.findByRole('heading', { name: 'Ada Lovelace' })).toBeInTheDocument();
    const name = screen.getByLabelText('Display name');
    expect(name).toHaveAttribute('readonly');
    expect(name).toBeEnabled();
    expect(name).toHaveValue('Ada Lovelace');
    expect(screen.queryByRole('button', { name: 'Save changes' })).toBeNull();
    expect(screen.queryByRole('button', { name: /reset password/i })).not.toBeInTheDocument();
  });

  it('defers fetching the assignable role catalog until the Roles tab is opened', async () => {
    const user = userEvent.setup();
    renderDetail();

    expect(await screen.findByRole('heading', { name: 'Ada Lovelace' })).toBeInTheDocument();
    expect(mockApi.roles.getRoles).not.toHaveBeenCalled();

    await user.click(screen.getByRole('tab', { name: /roles/i }));
    await waitFor(() => expect(mockApi.roles.getRoles).toHaveBeenCalledOnce());
  });
});
