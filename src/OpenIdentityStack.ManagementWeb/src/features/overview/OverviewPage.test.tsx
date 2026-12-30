import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { OverviewPage } from './OverviewPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

beforeEach(() => {
  resetApiMocks();
  mockApi.users.getUsers.mockResolvedValue(page([], { totalCount: 3 }));
  mockApi.applications.getApplications.mockResolvedValue(page([], { totalCount: 7 }));
  mockApi.sessions.getSessions.mockResolvedValue(page([], { totalCount: 6 }));
  mockApi.providers.getProviders.mockResolvedValue([{ id: 'p1' }, { id: 'p2' }]);
  mockApi.audit.getAuditEntries.mockResolvedValue(page([]));
  mockApi.users.getAccessRequests.mockResolvedValue([]);
  mockApi.settings.getIdentityHealth.mockResolvedValue({ checks: [] });
});

describe('OverviewPage', () => {
  it('links directly to authorized work with no directory or metrics permissions', () => {
    renderManagementWeb(<OverviewPage />, { auth: makeAuth({ permissions: ['application-permissions:read'] }) });
    expect(screen.getByRole('link', { name: 'Application permissions' })).toHaveAttribute('href', '/application-permissions');
    expect(screen.queryByRole('link', { name: 'Provisioning' })).not.toBeInTheDocument();
    expect(mockApi.users.getUsers).not.toHaveBeenCalled();
    expect(mockApi.audit.getAuditEntries).not.toHaveBeenCalled();
  });

  it('distinguishes no management access from an empty directory', () => {
    renderManagementWeb(<OverviewPage />, { auth: makeAuth({ permissions: [] }) });
    expect(screen.getByText(/contact your administrator/i)).toBeVisible();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });

  it('only retries failed, authorized reads and distinguishes unavailable from zero', async () => {
    mockApi.users.getUsers.mockRejectedValueOnce(new Error('Offline'));
    renderManagementWeb(<OverviewPage />, { auth: makeAuth({ permissions: ['users:read', 'applications:read'] }) });
    expect(await screen.findByText('Unavailable')).toBeVisible();
    await userEvent.click(screen.getByRole('button', { name: 'Retry unavailable data' }));
    expect(await screen.findByText('3')).toBeVisible();
    expect(mockApi.applications.getApplications).toHaveBeenCalledTimes(1);
    expect(mockApi.settings.getIdentityHealth).not.toHaveBeenCalled();
  });
  it('surfaces actionable requests and health exceptions and links to matching events', async () => {
    mockApi.users.getAccessRequests.mockResolvedValue([{ isOwn: true }, { isOwn: false }]);
    mockApi.settings.getIdentityHealth.mockResolvedValue({ checks: [
      { title: 'Providers', status: 'warning' }, { title: 'Credentials', status: 'critical' },
      { title: 'Permissions', status: 'warning' }, { title: 'Issuer', status: 'healthy' },
    ] });
    mockApi.audit.getAuditEntries.mockResolvedValue(page([{ id: 'a', entityId: 'user 1', action: 'User.Disabled' }]));
    renderManagementWeb(<OverviewPage />, { auth: makeAuth() });
    expect(await screen.findByText('1 access request awaiting your review')).toBeVisible();
    expect(await screen.findByText('1 critical check · Credentials')).toBeVisible();
    expect(screen.getByText('2 warnings · Providers, Permissions')).toBeVisible();
    expect(screen.getByRole('link', { name: 'Open health report' })).toHaveAttribute('href', '/identity-health');
    expect(screen.getByRole('link', { name: /User disabled · user 1/ })).toHaveAttribute('href', '/audit-entries?action=User.Disabled&entityId=user+1');
  });
  it('resolves the affected user and preserves the exact audit filter', async () => {
    mockApi.audit.getAuditEntries.mockResolvedValue(page([{ id: 'a', userId: 'actor', entityType: 'User', entityId: 'u1', action: 'UserUpdated' }]));
    mockApi.users.getUser.mockResolvedValue({ id: 'u1', displayName: 'Ada' });
    renderManagementWeb(<OverviewPage />, { auth: makeAuth() });
    expect(await screen.findByRole('link', { name: /User updated · Ada/ })).toHaveAttribute('href', '/audit-entries?action=UserUpdated&entityId=u1');
    expect(mockApi.users.getUser).toHaveBeenCalledWith('u1');
  });
  it('uses the recorded subject identifier when the directory is restricted', async () => {
    mockApi.audit.getAuditEntries.mockResolvedValue(page([{ id: 'a', entityType: 'User', entityId: 'u1', action: 'UserUpdated' }]));
    renderManagementWeb(<OverviewPage />, { auth: makeAuth({ permissions: ['audit-logs:read'] }) });
    expect(await screen.findByRole('link', { name: /User updated · u1/ })).toBeVisible();
    expect(mockApi.users.getUser).not.toHaveBeenCalled();
  });
  it('shows tenant stat counts from the list endpoints', async () => {
    renderManagementWeb(<OverviewPage />, { auth: makeAuth() });

    expect(await screen.findByText('3')).toBeInTheDocument(); // Users
    expect(screen.getByText('7')).toBeInTheDocument(); // Applications
    expect(screen.getByText('6')).toBeInTheDocument(); // Active sessions
  });

  it('links to the domains the operator can access', async () => {
    renderManagementWeb(<OverviewPage />, { auth: makeAuth() });

    expect(await screen.findByRole('link', { name: /users/i })).toHaveAttribute('href', '/users');
    expect(screen.getByRole('link', { name: /applications/i })).toHaveAttribute('href', '/applications');
    expect(screen.queryByRole('link', { name: 'Groups' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: /identity providers/i })).toHaveAttribute('href', '/providers');
  });

  it('hides domains the operator lacks permission for', async () => {
    renderManagementWeb(<OverviewPage />, { auth: makeAuth({ permissions: ['users:read'] }) });

    const heading = await screen.findByRole('heading', { name: /^overview$/i });
    expect(heading).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /users/i })).toHaveAttribute('href', '/users');
    expect(screen.queryByRole('link', { name: /applications/i })).not.toBeInTheDocument();
    expect(mockApi.users.getAccessRequests).not.toHaveBeenCalled();
    expect(mockApi.settings.getIdentityHealth).not.toHaveBeenCalled();
  });
});
