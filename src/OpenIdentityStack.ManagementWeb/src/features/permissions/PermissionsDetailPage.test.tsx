import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { PermissionsDetailPage } from './PermissionsDetailPage';

vi.mock('@/lib/api', async () => ({
  api: (await import('@/test/mock-api')).mockApi,
  getApiErrorMessage: (error: unknown) => String(error),
}));

const registry = mockApi.applicationPermissions;

beforeEach(() => {
  resetApiMocks();
  registry.getRegisteredApplication.mockResolvedValue({
    id: 'app', displayName: 'Orders', applicationIdentifier: 'orders', status: 'Active', permissions: [], maintainers: [],
  });
  registry.getApplicationPermissionHistory.mockResolvedValue({ removedPermissions: [] });
  registry.getApplicationPermissionDiagnostics.mockResolvedValue({ issues: [] });
});

it.each([
  ['History', registry.getApplicationPermissionHistory, 'No removed permissions on record.'],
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
  expect(screen.queryByRole('tab', { name: /History|Diagnostics/ })).toBeNull();
  expect(registry.getApplicationPermissionHistory).not.toHaveBeenCalled();
  expect(registry.getApplicationPermissionDiagnostics).not.toHaveBeenCalled();
});

it('defers history and diagnostics queries until an admin opens those tabs', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<PermissionsDetailPage />, {
    auth: makeAuth({ permissions: ['application-permissions:read', 'application-permissions:admin'] }),
  });
  expect(await screen.findByRole('tab', { name: 'Permissions (0)' })).toBeVisible();
  expect(registry.getApplicationPermissionHistory).not.toHaveBeenCalled();
  expect(registry.getApplicationPermissionDiagnostics).not.toHaveBeenCalled();

  await user.click(screen.getByRole('tab', { name: 'History' }));
  expect(await screen.findByText('No removed permissions on record.')).toBeVisible();
  expect(registry.getApplicationPermissionHistory).toHaveBeenCalledOnce();
  expect(registry.getApplicationPermissionDiagnostics).not.toHaveBeenCalled();

  await user.click(screen.getByRole('tab', { name: 'Diagnostics' }));
  expect(await screen.findByText('No diagnostic issues found.')).toBeVisible();
  expect(registry.getApplicationPermissionDiagnostics).toHaveBeenCalledOnce();
});
