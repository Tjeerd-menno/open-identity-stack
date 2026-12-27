import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { AccessExplorer } from './AccessExplorer';
import { WhatIfPanel } from './WhatIfPanel';
import { ApplicationDetailPage } from './ApplicationDetailPage';

vi.mock('@/lib/api', async () => {
  const { mockApi } = await import('@/test/mock-api');
  return { api: mockApi, getApiErrorMessage: (error: unknown) => String(error) };
});

beforeEach(() => {
  resetApiMocks();
  mockApi.applications.getApplication.mockResolvedValue({
    id: 'app', clientId: 'web', displayName: 'Orders', profile: 'Web', clientType: 'Confidential',
    status: 'Active', allowedGrantTypes: ['authorization_code'], allowedScopes: ['orders'], createdAt: '2026-06-01T00:00:00Z',
  });
  mockApi.applications.listApplicationCredentials.mockResolvedValue([]);
});

it('previews group access, distinguishes ceiling exclusions and clears the comparison on change', async () => {
  const user = userEvent.setup();
  mockApi.roles.getRoles.mockResolvedValue(page([{ id: 'role', name: 'operator', isActive: true }]));
  mockApi.groups.getGroups.mockResolvedValue(page([{ id: 'group', name: 'Finance' }]));
  mockApi.applications.previewDelegatedAccess.mockResolvedValue({
    permissions: [
      { permission: 'orders:read', grantedBefore: false, grantedAfter: true, allowedByClient: true },
      { permission: 'orders:write', grantedBefore: false, grantedAfter: true, allowedByClient: false },
      { permission: 'orders:approve', grantedBefore: true, grantedAfter: true, allowedByClient: true },
    ],
  });
  renderManagementWeb(<WhatIfPanel applicationId="app" resourceId="api" userId="alice" />);
  await user.click(screen.getByRole('button', { name: 'What-if analysis' }));
  await user.click(screen.getByRole('combobox', { name: 'Proposed change' }));
  await user.click(await screen.findByRole('option', { name: 'Add group membership' }));
  const group = screen.getByRole('combobox', { name: 'Group' });
  await waitFor(() => expect(group).toBeEnabled());
  await user.click(group);
  await user.click(await screen.findByRole('option', { name: 'Finance' }));
  expect(await screen.findByText('2 gained')).toBeVisible();
  expect(mockApi.applications.previewDelegatedAccess).toHaveBeenCalledWith('app', 'api', 'alice', 'add-group', 'group');
  expect(screen.getByText('Blocked by ceiling')).toBeVisible();
  expect(screen.getByText('Added')).toBeVisible();
  expect(screen.queryByText('orders:approve')).toBeNull();
  await user.click(screen.getByLabelText('Show unchanged'));
  expect(screen.getByText('Still included')).toBeVisible();
  await user.click(screen.getByRole('combobox', { name: 'Proposed change' }));
  await user.click(await screen.findByRole('option', { name: 'Remove direct role' }));
  expect(screen.queryByText('2 gained')).toBeNull();
  expect(mockApi.applications.previewDelegatedAccess).toHaveBeenCalledTimes(1);
});

it('keeps the explorer and user lookup hidden with only application read access', async () => {
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth({ permissions: ['applications:read'] }) });
  expect(await screen.findByRole('tab', { name: 'Resource access' })).toBeVisible();
  expect(screen.queryByRole('tab', { name: 'Access Explorer' })).toBeNull();
  expect(mockApi.users.getUsers).not.toHaveBeenCalled();
});

it('shows a failed credentials read without a zero count and retries it', async () => {
  const user = userEvent.setup();
  mockApi.applications.listApplicationCredentials.mockRejectedValueOnce(new Error('Credentials unavailable'));
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth({ permissions: ['applications:read'] }) });
  await user.click(await screen.findByRole('tab', { name: /^Credentials/ }));
  expect(screen.queryByText('No credentials')).toBeNull();
  expect(await screen.findByText(/Credentials unavailable/)).toBeVisible();
  expect(screen.queryByRole('tab', { name: 'Credentials (0)' })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByText('No credentials')).toBeVisible();
  expect(screen.getByRole('tab', { name: 'Credentials (0)' })).toBeVisible();
  expect(mockApi.applications.listApplicationCredentials).toHaveBeenCalledTimes(2);
});

it('shows both sides of the decision, filters locally and clears old results when switching users', async () => {
  const user = userEvent.setup();
  mockApi.users.getUsers.mockResolvedValue(page([
    { id: 'alice', displayName: 'Alice', email: 'alice@example.com' },
    { id: 'bob', displayName: 'Bob', email: 'bob@example.com' },
  ]));
  mockApi.applications.listProtectedResources.mockResolvedValue([{ id: 'api', displayName: 'Orders', scope: 'orders', audience: 'urn:orders' }]);
  mockApi.applications.explainDelegatedAccess.mockResolvedValueOnce({ roleSources: [
    { role: 'operator', direct: true, groups: ['Finance', 'Accounting'] },
    { role: 'auditor', direct: false, groups: ['Audit'] },
  ], permissions: [
    { permission: 'orders:read', matchingRoles: ['operator'], allowedByClient: true, included: true },
    { permission: 'orders:write', matchingRoles: ['operator'], allowedByClient: false, included: false },
  ] }).mockResolvedValueOnce({ blocker: 'User is missing or inactive.', permissions: [], roleSources: [] });
  renderManagementWeb(<AccessExplorer applicationId="app" />);
  const choose = async (name: string, label: RegExp) => {
    const select = screen.getByRole('combobox', { name });
    await waitFor(() => expect(select).toBeEnabled());
    await user.click(select);
    await user.click(await screen.findByRole('option', { name: label }));
  };
  await choose('User', /Alice/);
  await choose('Protected resource', /Orders/);
  expect(await screen.findByText('1 of 2 permissions included')).toBeVisible();
  expect(mockApi.applications.explainDelegatedAccess).toHaveBeenCalledWith('app', 'api', 'alice');
  await user.type(screen.getByLabelText('Filter permissions'), 'write');
  expect(screen.queryByText('orders:read')).toBeNull();
  expect(screen.getByText('Blocked')).toBeVisible();
  expect(screen.getByText('operator')).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'View paths for orders:write' }));
  expect(await screen.findByRole('dialog', { name: 'Permission inheritance' })).toBeVisible();
  expect(screen.getByRole('list', { name: 'Direct role operator' })).toHaveTextContent('Alice');
  expect(screen.getByRole('list', { name: 'Via Finance and operator' })).toHaveTextContent('orders:write');
  expect(screen.getByRole('list', { name: 'Via Accounting and operator' })).toHaveTextContent('Alice');
  expect(screen.queryByText('Audit')).toBeNull();
  expect(screen.getByText(/application ceiling excludes/)).toBeVisible();
  await user.keyboard('{Escape}');
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  await choose('User', /Bob/);
  expect(await screen.findByText('User is missing or inactive.')).toBeVisible();
  expect(screen.queryByText('orders:write')).toBeNull();
});
