import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { all, rolesAll, rolesDelete, rolesRead, rolesWrite } from '@/lib/generated-permissions';
import { AppRoutes } from '@/routes/AppRoutes';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';

vi.mock('@/lib/api', async () => ({
  api: (await import('@/test/mock-api')).mockApi,
  getApiErrorMessage: (error: unknown) => String(error),
}));

beforeEach(resetApiMocks);

describe.each([rolesWrite, rolesDelete])('with only %s', (permission) => {
  it.each(['/roles', '/roles/r1'])('requires read access to open %s', async (path) => {
    renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions: [permission] }), initialEntries: [path] });
    expect(await screen.findByText('Access denied')).toBeInTheDocument();
    expect(mockApi.roles.getRoles).not.toHaveBeenCalled();
    expect(mockApi.roles.getRole).not.toHaveBeenCalled();
  });
});

describe.each([
  { permissions: [rolesRead, rolesWrite], isSystemRole: false, canWrite: true, canDelete: false },
  { permissions: [rolesRead, rolesDelete], isSystemRole: false, canWrite: false, canDelete: true },
  { permissions: [rolesRead], isSystemRole: false, canWrite: false, canDelete: false },
  { permissions: [rolesAll], isSystemRole: false, canWrite: true, canDelete: true },
  { permissions: [all], isSystemRole: false, canWrite: true, canDelete: true },
  { permissions: [all], isSystemRole: true, canWrite: true, canDelete: false },
])('role actions with $permissions (system: $isSystemRole)', ({ permissions, isSystemRole, canWrite, canDelete }) => {
  const role = { id: 'r1', name: 'billing', displayName: 'Billing', isSystemRole, isActive: true, permissions: [] };

  beforeEach(() => {
    mockApi.roles.getRoles.mockResolvedValue(page([role]));
    mockApi.roles.getRole.mockResolvedValue(role);
    mockApi.roles.getPlatformPermissionCatalog.mockResolvedValue({ items: [] });
    mockApi.roles.deleteRole.mockResolvedValue(undefined);
  });

  it('gates row deletion separately from creation', async () => {
    const user = userEvent.setup();
    renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions }), initialEntries: ['/roles'] });
    await user.click(await screen.findByRole('button', { name: 'Row actions' }));
    const item = await screen.findByRole('menuitem', { name: 'Delete role' });
    expect(!!screen.queryByRole('button', { name: 'Create role' })).toBe(canWrite);
    if (!canDelete) {
      expect(item).toBeDisabled();
      return;
    }
    await user.click(item);
    await confirmDeletion(user);
  });

  it('gates settings deletion separately from editing', async () => {
    const user = userEvent.setup();
    renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions }), initialEntries: ['/roles/r1'] });
    await user.click(await screen.findByRole('tab', { name: 'Settings' }));
    expect(!!screen.queryByRole('button', { name: 'Save changes' })).toBe(canWrite && !isSystemRole);
    if (!canDelete) {
      expect(screen.queryByRole('button', { name: 'Delete role' })).not.toBeInTheDocument();
      return;
    }
    await user.click(screen.getByRole('button', { name: 'Delete role' }));
    await confirmDeletion(user);
  });
});

async function confirmDeletion(user: ReturnType<typeof userEvent.setup>) {
  const dialog = await screen.findByRole('dialog');
  expect(mockApi.roles.deleteRole).not.toHaveBeenCalled();
  await user.click(within(dialog).getByRole('button', { name: 'Delete role' }));
  await waitFor(() => expect(mockApi.roles.deleteRole).toHaveBeenCalledWith('r1'));
}
