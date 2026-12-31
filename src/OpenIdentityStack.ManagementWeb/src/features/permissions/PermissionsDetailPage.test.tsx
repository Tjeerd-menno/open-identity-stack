import { screen, waitFor, within } from '@testing-library/react';
import { useQueryClient } from '@tanstack/react-query';
import { Route, Routes } from 'react-router';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { PermissionsDetailPage } from './PermissionsDetailPage';

vi.mock('@/lib/api', async () => ({
  api: (await import('@/test/mock-api')).mockApi,
  getApiErrorMessage: (error: unknown) => String(error),
}));

const registry = mockApi.applicationPermissions;
const userId = 'c70b83ad-0b23-4bd3-8077-3df0354ada62';
const groupId = 'a2a82c2e-60ae-401d-a738-2ab4b6ba843b';

beforeEach(() => {
  resetApiMocks();
  registry.getRegisteredApplication.mockResolvedValue({
    id: 'app', displayName: 'Orders', applicationIdentifier: 'orders', status: 'Active', permissions: [], maintainers: [],
    ownerType: 'Group', ownerId: 'finance', concurrencyToken: 3,
  });
  registry.getApplicationPermissionHistory.mockResolvedValue({ removedPermissions: [] });
  registry.getApplicationPermissionDiagnostics.mockResolvedValue({ issues: [] });
});

it('protects registration edits across tabs and releases navigation on save', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<Routes>
    <Route path="/application-permissions/:registrationId" element={<PermissionsDetailPage />} />
    <Route path="/application-permissions" element={<p>Directory</p>} />
  </Routes>, { auth: makeAuth(), initialEntries: ['/application-permissions/app'] });
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  await user.type(screen.getByLabelText('Display name'), ' draft');
  await user.click(screen.getByRole('tab', { name: 'Permissions (0)' }));
  const back = screen.getByRole('link', { name: 'Back to application permissions' });
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
  await user.click(back);
  expect(await screen.findByRole('dialog')).toHaveTextContent('Discard unsaved registration changes?');
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  await user.click(screen.getByRole('tab', { name: 'Settings' }));
  expect(screen.getByLabelText('Display name')).toHaveValue('Orders draft');
  await user.click(screen.getByRole('button', { name: 'Save changes' }));
  await waitFor(() => expect(registry.updateRegisteredApplication).toHaveBeenCalledOnce());
  await waitFor(() => expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true));
  await user.click(back);
  expect(await screen.findByText('Directory')).toBeVisible();
});

it('requires a successful review and explicit acknowledgement before disabling a registration', async () => {
  const user = userEvent.setup();
  function RefreshDependencies() {
    const cache = useQueryClient();
    return <button onClick={() => void cache.invalidateQueries({ queryKey: ['application-permission', 'app', 'dependencies'] })}>Refresh roles</button>;
  }
  registry.getRegisteredApplication.mockResolvedValue({
    id: 'app', displayName: 'Orders', applicationIdentifier: 'orders', status: 'Active', concurrencyToken: 4, maintainers: [],
    permissions: [{ id: 'permission', fullPermissionKey: 'orders:reports:read' }],
  });
  registry.getPermissionDependencies.mockRejectedValueOnce(new Error('Unavailable'))
    .mockResolvedValue([{ dependentName: 'Analyst', isActive: true }]);
  renderManagementWeb(<><RefreshDependencies /><PermissionsDetailPage /></>, { auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:write'] }) });
  const refresh = screen.getByRole('button', { name: 'Refresh roles' });
  await user.click(await screen.findByRole('button', { name: 'Disable' }));
  const review = within(await screen.findByRole('dialog'));
  const confirm = review.getByRole('button', { name: 'Disable registration' });
  expect(confirm).toBeDisabled();
  await user.click(await review.findByRole('button', { name: 'Retry' }));
  expect(await review.findByText('Analyst')).toBeVisible();
  expect(registry.getPermissionDependencies).toHaveBeenCalledWith('permission');
  expect(confirm).toBeDisabled();
  await user.click(review.getByRole('checkbox'));
  registry.getPermissionDependencies.mockResolvedValue([{ dependentName: 'Manager', isActive: true }]);
  await user.click(refresh);
  expect(await review.findByText('Manager')).toBeVisible();
  expect(confirm).toBeDisabled();
  await user.click(review.getByRole('checkbox'));
  expect(registry.changeApplicationLifecycle).not.toHaveBeenCalled();
  await user.click(confirm);
  await waitFor(() => expect(registry.changeApplicationLifecycle).toHaveBeenCalledWith('app', {
    status: 'Disabled', acknowledgeDependencies: true, concurrencyToken: 4,
  }));
});

it('limits simultaneous role lookups and stops on a failed dependency batch', async () => {
  const user = userEvent.setup();
  const permissions = Array.from({ length: 10 }, (_, n) => ({ id: String(n), fullPermissionKey: `orders:item${n}:read` }));
  registry.getRegisteredApplication.mockResolvedValue({
    id: 'app', displayName: 'Orders', applicationIdentifier: 'orders', status: 'Active', permissions, maintainers: [],
  });
  let release!: () => void;
  const firstBatch = new Promise<void>((resolve) => { release = resolve; });
  registry.getPermissionDependencies.mockImplementation(async (id) => {
    if (id === '4') throw new Error('Dependency unavailable');
    await firstBatch;
    return [];
  });
  renderManagementWeb(<PermissionsDetailPage />, { auth: makeAuth() });
  await user.click(await screen.findByRole('button', { name: 'Disable' }));
  expect(registry.getPermissionDependencies).toHaveBeenCalledTimes(4);
  release();
  expect(await screen.findByText(/Dependency unavailable/)).toBeVisible();
  expect(registry.getPermissionDependencies).toHaveBeenCalledTimes(8);
  expect(screen.getByRole('button', { name: 'Disable registration' })).toBeDisabled();
});

it('resolves both owners, retries a failed destination lookup and preserves input on cancellation', async () => {
  const user = userEvent.setup();
  registry.getRegisteredApplication.mockResolvedValue({
    id: 'app', displayName: 'Orders', applicationIdentifier: 'orders', status: 'Active', permissions: [], maintainers: [],
    ownerType: 'Group', ownerId: groupId, concurrencyToken: 3,
  });
  mockApi.groups.getGroup.mockRejectedValueOnce(new Error('Unavailable')).mockResolvedValue({ id: groupId, name: 'Finance' });
  mockApi.users.getUser.mockRejectedValueOnce(new Error('Unavailable')).mockResolvedValue({ id: userId, displayName: 'Alex' });
  renderManagementWeb(<PermissionsDetailPage />, { auth: makeAuth() });
  await user.click(await screen.findByRole('button', { name: 'Retry owner lookup' }));
  expect((await screen.findAllByText('Finance'))[0]).toBeVisible();
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  const field = screen.getByLabelText('New owner ID');
  await user.type(field, 'alex');
  await user.click(screen.getByRole('button', { name: 'Review transfer' }));
  expect(await screen.findByText(/in UUID format/)).toBeVisible();
  expect(mockApi.users.getUser).not.toHaveBeenCalled();
  await user.clear(field);
  await user.paste(userId);
  await user.click(screen.getByRole('button', { name: 'Review transfer' }));
  const review = within(await screen.findByRole('dialog'));
  expect(review.getByText('Finance')).toBeVisible();
  expect(review.getByText(`User · ${userId}`)).toBeVisible();
  expect(review.getByRole('button', { name: 'Transfer ownership' })).toBeDisabled();
  await user.click(await review.findByRole('button', { name: 'Retry' }));
  expect(await review.findByText('Alex')).toBeVisible();
  expect(review.getByRole('button', { name: 'Transfer ownership' })).toBeEnabled();
  await user.click(review.getByRole('button', { name: 'Cancel' }));
  expect(registry.transferApplicationOwnership).not.toHaveBeenCalled();
  expect(field).toHaveValue(userId);
});

it('uses a directory result for the ownership review and clears it when the owner type changes', async () => {
  const user = userEvent.setup();
  mockApi.users.getUsers.mockResolvedValue(page([{ id: userId, displayName: 'Alex', email: 'alex@example.org' }]));
  mockApi.users.getUser.mockResolvedValue({ id: userId, displayName: 'Alex' });
  renderManagementWeb(<PermissionsDetailPage />, {
    auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:admin', 'users:read'] }),
  });
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  await user.type(screen.getByRole('combobox', { name: 'Find user' }), 'alex');
  await user.click(await screen.findByRole('option', { name: /Alex.*alex@example.org/ }));
  expect(screen.getByLabelText('New owner ID')).toHaveValue(userId);
  await user.click(screen.getByRole('button', { name: 'Review transfer' }));
  const review = within(await screen.findByRole('dialog'));
  expect(await review.findByText('Alex')).toBeVisible();
  expect(mockApi.users.getUser).toHaveBeenCalledWith(userId);
  await user.click(review.getByRole('button', { name: 'Cancel' }));
  await user.click(screen.getByRole('combobox', { name: 'New owner type' }));
  await user.click(await screen.findByRole('option', { name: 'Group' }));
  expect(screen.getByLabelText('New owner ID')).toHaveValue('');
  expect(screen.queryByRole('combobox', { name: 'Find group' })).toBeNull();
  expect(mockApi.groups.getGroups).not.toHaveBeenCalled();
  expect(registry.transferApplicationOwnership).not.toHaveBeenCalled();
});

it('searches only a readable maintainer directory and clears a previous ID on a new search', async () => {
  const user = userEvent.setup();
  mockApi.groups.getGroups.mockResolvedValue(page([{ id: groupId, name: 'Finance' }]));
  mockApi.groups.getGroup.mockResolvedValue({ id: groupId, name: 'Finance' });
  renderManagementWeb(<PermissionsDetailPage />, {
    auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:admin', 'groups:read'] }),
  });
  await user.click(await screen.findByRole('tab', { name: /Maintainers/ }));
  expect(screen.queryByRole('combobox', { name: 'Find user' })).toBeNull();
  await user.click(screen.getByLabelText('Maintainer ID'));
  await user.paste(userId);
  await user.click(screen.getByRole('combobox', { name: 'Maintainer type' }));
  await user.click(await screen.findByRole('option', { name: 'Group' }));
  const id = screen.getByLabelText('Maintainer ID');
  expect(id).toHaveValue('');
  const search = screen.getByRole('combobox', { name: 'Find group' });
  await user.type(search, 'fin');
  await user.click(await screen.findByRole('option', { name: /Finance/ }));
  expect(id).toHaveValue(groupId);
  expect(search).toHaveValue('');
  await user.type(search, 'finance');
  expect(id).toHaveValue('');
  await user.click(await screen.findByRole('option', { name: /Finance/ }));
  await user.click(screen.getByRole('button', { name: 'Review maintainer' }));
  const review = within(await screen.findByRole('dialog', { name: 'Add maintainer to Orders?' }));
  expect(await review.findByText('Finance')).toBeVisible();
  expect(registry.addDelegatedMaintainer).not.toHaveBeenCalled();
  await user.click(review.getByRole('button', { name: 'Add maintainer' }));
  await waitFor(() => expect(registry.addDelegatedMaintainer).toHaveBeenCalledWith('app', {
    principalId: groupId, principalType: 'Group', concurrencyToken: 3,
  }));
  expect(mockApi.users.getUsers).not.toHaveBeenCalled();
});

it('reviews manual IDs without fetching an unauthorized directory and preserves the ID on cancel', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<PermissionsDetailPage />, {
    auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:admin'] }),
  });
  await user.click(await screen.findByRole('tab', { name: /Maintainers/ }));
  const input = screen.getByLabelText('Maintainer ID');
  await user.click(input);
  await user.paste(userId);
  await user.click(screen.getByRole('button', { name: 'Review maintainer' }));
  const dialog = await screen.findByRole('dialog');
  expect(dialog).toHaveTextContent(userId);
  expect(dialog).toHaveTextContent(/Verify the ID independently/);
  expect(mockApi.users.getUser).not.toHaveBeenCalled();
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(input).toHaveValue(userId);
  expect(registry.addDelegatedMaintainer).not.toHaveBeenCalled();
});

it('identifies and confirms the delegated maintainer before removal', async () => {
  const user = userEvent.setup();
  registry.getRegisteredApplication.mockResolvedValue({
    id: 'app', displayName: 'Orders', applicationIdentifier: 'orders', status: 'Active', permissions: [],
    maintainers: [{ id: '1', principalType: 'User', principalId: userId }], ownerType: 'Group', ownerId: 'finance', concurrencyToken: 3,
  });
  mockApi.users.getUser.mockResolvedValue({ id: userId, displayName: 'Morgan' });
  renderManagementWeb(<PermissionsDetailPage />, { auth: makeAuth() });
  await user.click(await screen.findByRole('tab', { name: /Maintainers/ }));
  await user.click(screen.getByRole('button', { name: `Remove maintainer User ${userId}` }));
  const review = within(await screen.findByRole('dialog', { name: 'Remove maintainer from Orders?' }));
  expect(await review.findByText('Morgan')).toBeVisible();
  expect(registry.removeDelegatedMaintainer).not.toHaveBeenCalled();
  await user.click(review.getByRole('button', { name: 'Remove maintainer' }));
  await waitFor(() => expect(registry.removeDelegatedMaintainer).toHaveBeenCalledWith('app', userId, 3));
});

it('does not request user details and flags an unverified destination without directory read access', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<PermissionsDetailPage />, {
    auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:admin'] }),
  });
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  await user.click(screen.getByLabelText('New owner ID'));
  await user.paste(userId);
  await user.click(screen.getByRole('button', { name: 'Review transfer' }));
  expect(await screen.findByText(/Unverified destination/)).toBeVisible();
  expect(mockApi.users.getUsers).not.toHaveBeenCalled();
  expect(mockApi.users.getUser).not.toHaveBeenCalled();
  expect(registry.transferApplicationOwnership).not.toHaveBeenCalled();
});

it('retains the permission draft on Escape until an explicit discard', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<PermissionsDetailPage />, { auth: makeAuth() });
  await user.click(await screen.findByRole('button', { name: 'Add permission' }));
  const modal = within(await screen.findByRole('dialog'));
  const category = modal.getByLabelText('Category');
  await user.type(category, 'Reporting');
  await user.keyboard('{Escape}');
  const discard = within(await screen.findByRole('dialog', { name: /Discard permission draft/ }));
  await user.click(discard.getByRole('button', { name: 'Cancel' }));
  expect(category).toHaveValue('Reporting');
  await waitFor(() => expect(category).toHaveFocus());
  await user.click(modal.getByRole('button', { name: 'Cancel' }));
  await user.click(within(await screen.findByRole('dialog', { name: /Discard permission draft/ })).getByRole('button', { name: 'Cancel' }));
  await waitFor(() => expect(category).toHaveFocus());
  await user.keyboard('{Escape}');
  await user.click(await screen.findByRole('button', { name: 'Discard draft' }));
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(registry.addApplicationPermission).not.toHaveBeenCalled();
});

it('rejects invalid permission keys locally and accepts resource:action', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<PermissionsDetailPage />, { auth: makeAuth() });
  await user.click(await screen.findByRole('button', { name: 'Add permission' }));
  const dialog = within(await screen.findByRole('dialog'));
  const key = dialog.getByPlaceholderText('reports:read');
  await user.type(key, 'reports.read');
  await user.type(dialog.getByPlaceholderText('Read reports'), 'Read reports');
  await user.click(dialog.getByRole('button', { name: 'Add permission' }));
  expect(await dialog.findByText(/separated by a colon/)).toBeVisible();
  expect(registry.addApplicationPermission).not.toHaveBeenCalled();
  await user.clear(key);
  await user.type(key, 'reports:read');
  await user.click(dialog.getByRole('button', { name: 'Add permission' }));
  await waitFor(() => expect(registry.addApplicationPermission).toHaveBeenCalledWith('app', expect.objectContaining({ permissionKey: 'reports:read' })));
});

it.each([
  ['Removed permissions', registry.getApplicationPermissionHistory, 'No removed permissions on record.'],
  ['Diagnostics', registry.getApplicationPermissionDiagnostics, 'No diagnostic issues found.'],
] as const)('shows failed %s reads separately from an empty result and retries', async (tab, read, empty) => {
  const user = userEvent.setup();
  read.mockRejectedValueOnce(new Error('Service unavailable'));
  renderManagementWeb(<PermissionsDetailPage />, { auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:admin'] }) });
  await user.click(await screen.findByRole('tab', { name: tab }));
  expect(screen.queryByText(empty)).toBeNull();
  expect(await screen.findByText(/Service unavailable/)).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByText(empty)).toBeVisible();
  expect(read).toHaveBeenCalledTimes(2);
});

it('keeps history and diagnostics private for registry editors without admin access', async () => {
  renderManagementWeb(<PermissionsDetailPage />, { auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:write'] }) });
  expect(await screen.findByRole('tab', { name: 'Permissions (0)' })).toBeVisible();
  expect(screen.queryByRole('tab', { name: /Removed permissions|Diagnostics/ })).toBeNull();
  expect(registry.getApplicationPermissionHistory).not.toHaveBeenCalled();
  expect(registry.getApplicationPermissionDiagnostics).not.toHaveBeenCalled();
});

it('links the registration ID to its audit trail when authorized', async () => {
  renderManagementWeb(<Routes>
    <Route path="/application-permissions/:registrationId" element={<PermissionsDetailPage />} />
  </Routes>, { auth: makeAuth(), initialEntries: ['/application-permissions/app'] });
  await userEvent.click(await screen.findByRole('tab', { name: 'Removed permissions' }));
  expect(await screen.findByRole('link', { name: 'View registration audit' })).toHaveAttribute('href', '/audit-entries?entityId=app');
});

it('defers history and diagnostics queries until an admin opens those tabs', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<PermissionsDetailPage />, {
    auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:admin'] }),
  });
  expect(await screen.findByRole('tab', { name: 'Permissions (0)' })).toBeVisible();
  expect(registry.getApplicationPermissionHistory).not.toHaveBeenCalled();
  expect(registry.getApplicationPermissionDiagnostics).not.toHaveBeenCalled();

  await user.click(screen.getByRole('tab', { name: 'Removed permissions' }));
  expect(await screen.findByText('No removed permissions on record.')).toBeVisible();
  expect(screen.queryByRole('link', { name: 'View registration audit' })).toBeNull();
  expect(registry.getApplicationPermissionHistory).toHaveBeenCalledOnce();
  expect(registry.getApplicationPermissionDiagnostics).not.toHaveBeenCalled();

  await user.click(screen.getByRole('tab', { name: 'Diagnostics' }));
  expect(await screen.findByText('No diagnostic issues found.')).toBeVisible();
  expect(registry.getApplicationPermissionDiagnostics).toHaveBeenCalledOnce();
});
