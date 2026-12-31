import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router';
import { beforeEach, expect, it, vi } from 'vitest';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { RoleDetailPage } from './RoleDetailPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithStringError);

beforeEach(() => {
  resetApiMocks();
  mockApi.roles.getPlatformPermissionCatalog.mockResolvedValue({ items: [] });
});

function renderRole(permissions: string[], grants = ['users:read']) {
  mockApi.roles.getRole.mockResolvedValue({
    id: 'r1', name: 'operator', displayName: 'Operator', isSystemRole: false, isActive: true, permissions: grants,
  });
  renderManagementWeb(<Routes>
    <Route path="/roles/:roleId" element={<RoleDetailPage />} />
    <Route path="/roles" element={<p>Role list</p>} />
  </Routes>,
    { auth: makeAuth({ permissions }), initialEntries: ['/roles/r1'] });
}

it('guards role settings across tabs until a save succeeds', async () => {
  const user = userEvent.setup();
  renderRole(['*']);
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  await user.type(screen.getByLabelText('Description'), 'New role');
  await user.click(screen.getByRole('tab', { name: /Permissions/ }));
  await user.click(screen.getByRole('tab', { name: 'Settings' }));
  const back = screen.getByRole('link', { name: 'Back to roles' });
  await user.click(back);
  await user.click(await screen.findByRole('button', { name: 'Cancel' }));
  expect(screen.getByLabelText('Description')).toHaveValue('New role');
  await user.click(screen.getByRole('button', { name: 'Save changes' }));
  await screen.findByText('Role updated');
  await user.click(back);
  expect(await screen.findByText('Role list')).toBeVisible();
});

it('shows catalog names and full permission keys to readers without granting edit access', async () => {
  mockApi.roles.getPlatformPermissionCatalog.mockResolvedValue({ items: [{ permission: 'users:read', displayName: 'Read users' }] });
  renderRole(['roles:read']);
  expect(await screen.findByText('Read users')).toBeVisible();
  expect(screen.getByText('users:read')).toBeVisible();
  expect(screen.queryByRole('button', { name: /Remove/ })).toBeNull();
});

it('distinguishes read and write grants for the same resource when removing a permission', async () => {
  const user = userEvent.setup();
  renderRole(['roles:read', 'roles:write'], ['orders:invoice:read', 'orders:invoice:write']);
  expect(await screen.findByText('orders')).toBeVisible();
  expect(screen.getByText('orders:invoice:read')).toBeVisible();
  expect(screen.getByText('orders:invoice:write')).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Remove orders:invoice:write' }));
  const review = await screen.findByRole('dialog', { name: 'Remove permission' });
  expect(review).toHaveTextContent('Remove orders:invoice:write from Operator');
  expect(mockApi.roles.updateRole).not.toHaveBeenCalled();
  expect(mockApi.roles.previewImpact).not.toHaveBeenCalled();
  await user.click(within(review).getByRole('button', { name: 'Remove permission' }));
  expect(mockApi.roles.updateRole).toHaveBeenCalledWith('r1', expect.objectContaining({ permissions: ['orders:invoice:read'] }));
});

it('shows impact before confirming removal and preserves role settings on cancellation', async () => {
  mockApi.roles.previewImpact.mockResolvedValue({ totalCount: 0, users: [] });
  renderRole(['*']);
  await userEvent.click(await screen.findByRole('tab', { name: 'Settings' }));
  await userEvent.type(screen.getByLabelText('Display name'), ' role');
  await userEvent.click(screen.getByRole('tab', { name: /Permissions/ }));
  await userEvent.click(screen.getByRole('button', { name: 'Remove users:read' }));
  expect(await screen.findByText(/No active users/)).toBeVisible();
  expect(mockApi.roles.previewImpact).toHaveBeenCalledWith('r1', 'remove-permission', 'users:read', 1);
  await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(mockApi.roles.updateRole).not.toHaveBeenCalled();
  await userEvent.click(screen.getByRole('tab', { name: 'Settings' }));
  expect(screen.getByLabelText('Display name')).toHaveValue('Operator role');
});

it('shows who would lose a role permission without updating the role', async () => {
  const user = userEvent.setup();
  mockApi.roles.previewImpact.mockResolvedValue({ totalCount: 1, users: [
    { id: 'alice', displayName: 'Alice', email: 'alice@example.com', permissions: ['users:read'] },
  ] });
  renderRole(['*']);
  await user.click(await screen.findByRole('button', { name: /Preview impact.*users:read/ }));
  expect(await screen.findByText('1 user would have different access')).toBeVisible();
  expect(screen.getByText('Alice')).toBeVisible();
  expect(mockApi.roles.previewImpact).toHaveBeenCalledWith('r1', 'remove-permission', 'users:read', 1);
  expect(mockApi.roles.updateRole).not.toHaveBeenCalled();
});

it('keeps removal pending until a failed impact preview is refreshed', async () => {
  mockApi.roles.previewImpact.mockRejectedValueOnce(new Error('Impact unavailable')).mockResolvedValue({ totalCount: 0, users: [] });
  renderRole(['*']);
  await userEvent.click(await screen.findByRole('button', { name: 'Remove users:read' }));
  const review = within(await screen.findByRole('dialog'));
  expect(await review.findByText(/Impact unavailable/)).toBeVisible();
  expect(review.getByRole('button', { name: 'Remove permission' })).toBeDisabled();
  await userEvent.click(review.getByRole('button', { name: 'Refresh' }));
  expect(await review.findByText(/No active users/)).toBeVisible();
  expect(review.getByRole('button', { name: 'Remove permission' })).toBeEnabled();
  expect(mockApi.roles.updateRole).not.toHaveBeenCalled();
});

it('requires the additional read permissions even for a role editor', async () => {
  renderRole(['roles:read', 'roles:write']);
  expect(await screen.findByLabelText('Remove users:read')).toBeVisible();
  expect(screen.queryByRole('button', { name: /Preview impact/ })).toBeNull();
  expect(mockApi.roles.previewImpact).not.toHaveBeenCalled();
});

it('retries a failed permission catalog without hiding the assigned permissions', async () => {
  mockApi.roles.getPlatformPermissionCatalog.mockRejectedValueOnce(new Error('Offline'));
  renderRole(['*']);
  expect(await screen.findByText('Could not load the permission catalog.')).toHaveAttribute('role', 'alert');
  expect(screen.getByText('users:read')).toBeVisible();
  expect(screen.queryByText(/No more permissions/)).toBeNull();
  await userEvent.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByText('No more permissions available to add.')).toBeVisible();
});
