import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router';
import { beforeEach, expect, it, vi } from 'vitest';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { RoleDetailPage } from './RoleDetailPage';

vi.mock('@/lib/api', async () => ({
  api: (await import('@/test/mock-api')).mockApi,
  getApiErrorMessage: (error: unknown) => String(error),
}));

beforeEach(() => {
  resetApiMocks();
  mockApi.roles.getRole.mockResolvedValue({
    id: 'r1', name: 'operator', displayName: 'Operator', isSystemRole: false, isActive: true, permissions: ['users:read'],
  });
  mockApi.roles.getPlatformPermissionCatalog.mockResolvedValue({ items: [] });
});

function renderRole(permissions: string[]) {
  renderManagementWeb(<Routes><Route path="/roles/:roleId" element={<RoleDetailPage />} /></Routes>,
    { auth: makeAuth({ permissions }), initialEntries: ['/roles/r1'] });
}

it('shows who would lose a role permission without updating the role', async () => {
  const user = userEvent.setup();
  mockApi.roles.previewImpact.mockResolvedValue({ totalCount: 1, users: [
    { id: 'alice', displayName: 'Alice', email: 'alice@example.com', permissions: ['users:read'] },
  ] });
  renderRole(['*']);
  await user.click(await screen.findByRole('button', { name: /Preview impact.*users:read/ }));
  expect(await screen.findByText('1 user would lose access')).toBeVisible();
  expect(screen.getByText('Alice')).toBeVisible();
  expect(mockApi.roles.previewImpact).toHaveBeenCalledWith('r1', 'remove-permission', 'users:read', 1);
  expect(mockApi.roles.updateRole).not.toHaveBeenCalled();
});

it('requires the additional read permissions even for a role editor', async () => {
  renderRole(['roles:read', 'roles:write']);
  expect(await screen.findByLabelText('Remove users:read')).toBeVisible();
  expect(screen.queryByRole('button', { name: /Preview impact/ })).toBeNull();
  expect(mockApi.roles.previewImpact).not.toHaveBeenCalled();
});
