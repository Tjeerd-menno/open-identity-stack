import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router';
import { expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page } from '@/test/mock-api';
import { RolesPage } from './roles/RolesPage';
import { RoleDetailPage } from './roles/RoleDetailPage';
import { PermissionsPage } from './permissions/PermissionsPage';
import { PermissionsDetailPage } from './permissions/PermissionsDetailPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

it('resolves owners only for readable directories', async () => {
  mockApi.applicationPermissions.getRegisteredApplications.mockResolvedValue(page([
    { id: 'a1', displayName: 'Billing', status: 'Active', ownerType: 'Group', ownerId: 'g1', ownerDisplayName: 'Finance' },
    { id: 'a2', displayName: 'Orders', status: 'Active', ownerType: 'User', ownerId: 'u2', ownerDisplayName: 'Hidden owner' },
  ]));
  renderManagementWeb(<PermissionsPage />, { auth: makeAuth({ permissions: ['application-permissions:read', 'groups:read'] }) });
  expect(await screen.findByText('Finance')).toBeVisible();
  expect(screen.getByText('u2')).toBeVisible();
  expect(screen.queryByText('Hidden owner')).not.toBeInTheDocument();
});

it.each([
  { path: '/roles', list: mockApi.roles.getRoles, search: 'roles', back: 'roles' },
  { path: '/application-permissions', list: mockApi.applicationPermissions.getRegisteredApplications, search: 'applications', back: 'application permissions' },
])('returns to the filtered row in $path after inspecting settings', async ({ path, list, search, back }) => {
  const user = userEvent.setup();
  const role = { id: 'r1', name: 'billing', displayName: 'Billing', permissions: [] };
  const app = { id: 'a1', displayName: 'Billing', applicationIdentifier: 'billing', status: 'Active',
    ownerType: 'Group', ownerId: 'finance', permissionCount: 0, permissions: [], maintainers: [] };
  mockApi.roles.getRoles.mockResolvedValue(page([role]));
  mockApi.roles.getRole.mockResolvedValue(role);
  mockApi.applicationPermissions.getRegisteredApplications.mockResolvedValue(page([app]));
  mockApi.applicationPermissions.getRegisteredApplication.mockResolvedValue(app);
  renderManagementWeb(<Routes>
    <Route path="/roles" element={<RolesPage />} />
    <Route path="/roles/:roleId" element={<RoleDetailPage />} />
    <Route path="/application-permissions" element={<PermissionsPage />} />
    <Route path="/application-permissions/:registrationId" element={<PermissionsDetailPage />} />
  </Routes>, { auth: makeAuth({ permissions: ['roles:read', 'application-permissions:read'] }), initialEntries: [path] });
  await user.type(await screen.findByLabelText(`Search ${search}`), 'bill');
  await waitFor(() => expect(list).toHaveBeenCalledWith(expect.objectContaining({ search: 'bill' })));
  const label = back === 'roles' ? 'Billing (billing)' : 'Billing';
  await user.click(screen.getByRole('link', { name: `Open ${label}` }));
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  expect(document.title).toContain(`${label} · `);
  await user.click(screen.getByRole('link', { name: `Back to ${back}` }));
  expect(await screen.findByLabelText(`Search ${search}`)).toHaveValue('bill');
  expect(await screen.findByRole('link', { name: `Open ${label}` })).toHaveFocus();
});
