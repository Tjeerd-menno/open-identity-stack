import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { SessionsPage } from './SessionsPage';
import { SessionDetailPage } from './SessionDetailPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

beforeEach(() => {
  resetApiMocks();
  mockApi.sessions.getSessions.mockResolvedValue(
    page([
      {
        id: 's1',
        userId: 'u1',
        ipAddress: '192.0.2.14',
        userAgent: 'Mozilla/5.0 (Macintosh) Chrome/124.0 Safari/537.36',
        status: 'Active',
        clientCount: 1,
        lastActivityAt: '2026-06-28T08:00:00Z',
        expiresAt: '2026-07-05T08:00:00Z',
        createdAt: '2026-06-28T07:00:00Z',
      },
    ])
  );
});

describe('SessionsPage', () => {
  it.each([true, false])('guards session application names and identifiers with applications read %s', async canRead => {
    const permissions = ['sessions:read', 'sessions:revoke'];
    if (canRead) permissions.push('applications:read');
    mockApi.sessions.getSession.mockResolvedValue({
      id: 's1', userId: 'u1', status: 'Active', userAgent: 'Chrome', clientCount: 2,
      applications: { inventory: 'Inventory portal', archived: null }, ipAddress: '192.0.2.14',
      createdAt: '2026-06-28T07:00:00Z', lastActivityAt: '2026-06-28T08:00:00Z', expiresAt: '2026-07-05T08:00:00Z',
    });
    renderManagementWeb(<SessionDetailPage />, { auth: makeAuth({ permissions }) });
    expect(await screen.findByText('Applications used in this session')).toBeVisible();
    expect(screen.getByText(canRead ? 'Inventory portal (inventory), archived' : 'Names unavailable')).toBeVisible();
    await userEvent.click(screen.getByRole('button', { name: 'Revoke session' }));
    const modal = await screen.findByRole('dialog');
    if (canRead) expect(modal).toHaveTextContent('Inventory portal (inventory), archived');
    else expect(document.body).not.toHaveTextContent(/inventory|archived/i);
  });

  it('names the specific account and device before revocation', async () => {
    const user = userEvent.setup();
    mockApi.users.getUser.mockResolvedValue({ id: 'u1', displayName: 'Ada', email: 'ada@example.org' });
    renderManagementWeb(<SessionsPage />, { auth: makeAuth() });
    expect(await screen.findByText('u1')).toBeVisible();
    expect(mockApi.users.getUser).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: /Row actions for user u1.*Chrome.*session s1/ }));
    await user.click(await screen.findByRole('menuitem', { name: 'Revoke session' }));
    expect(await screen.findByText(/ada@example.org.*u1.*Chrome.*192.0.2.14.*s1/)).toBeVisible();
    expect(mockApi.users.getUser).toHaveBeenCalledTimes(1);
    expect(mockApi.sessions.revokeSession).not.toHaveBeenCalled();
  });

  it('renders sessions with a derived device label and IP', async () => {
    renderManagementWeb(<SessionsPage />, { auth: makeAuth() });

    expect(await screen.findByText('192.0.2.14')).toBeInTheDocument();
    expect(screen.getByText('Chrome')).toBeInTheDocument();
    // "Active" also appears as a status-filter option, so scope to the table row.
    const row = screen.getByText('192.0.2.14').closest('tr');
    expect(row).not.toBeNull();
    expect(within(row as HTMLElement).getByText('Active')).toBeInTheDocument();
  });

  it('labels the logged-out filter while retaining its API value', async () => {
    renderManagementWeb(<SessionsPage />, { auth: makeAuth() });

    expect(await screen.findByText('192.0.2.14')).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Logged out');
    expect(screen.getAllByText('Logged out')).toHaveLength(2);
    expect(mockApi.sessions.getSessions).toHaveBeenLastCalledWith(expect.objectContaining({ status: 'LoggedOut' }));
  });

  it('names the authorized person and device without fetching each user', async () => {
    mockApi.sessions.getSessions.mockResolvedValue(page([{ id: 's1', userId: 'u1', userDisplayName: 'Ada', userEmail: 'ada@example.org',
      status: 'Active', userAgent: 'Mozilla Chrome', ipAddress: '192.0.2.14' }]));
    renderManagementWeb(<SessionsPage />, { auth: makeAuth() });
    expect(await screen.findByText('Ada')).toBeVisible();
    expect(screen.getByText('ada@example.org')).toBeVisible();
    await userEvent.click(screen.getByRole('button', { name: /Row actions for Ada.*ada@example.org.*Chrome/ }));
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Revoke session' }));
    expect(await screen.findByRole('dialog')).toHaveTextContent(/Ada.*ada@example.org.*u1.*Chrome/);
    expect(mockApi.users.getUser).not.toHaveBeenCalled();
  });

  it('uses the account identifier without a directory lookup for session-only operators', async () => {
    mockApi.sessions.getSessions.mockResolvedValue(page([{ id: 's1', userId: 'u1', userDisplayName: 'Ada', userEmail: 'ada@example.org',
      status: 'Active', userAgent: 'Mozilla Chrome', ipAddress: '192.0.2.14' }]));
    renderManagementWeb(<SessionsPage />, { auth: makeAuth({ permissions: ['sessions:read', 'sessions:revoke'] }) });
    await userEvent.click(await screen.findByRole('button', { name: /Row actions for user u1.*Chrome/ }));
    expect(screen.queryByText('ada@example.org')).not.toBeInTheDocument();
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Revoke session' }));
    expect(await screen.findByRole('dialog')).toHaveTextContent(/user u1.*Chrome/);
    expect(mockApi.users.getUser).not.toHaveBeenCalled();
  });
});
