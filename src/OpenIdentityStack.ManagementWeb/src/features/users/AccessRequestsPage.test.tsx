import { act, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { formatDateTime } from '@/lib/format';
import { ApprovalContext } from '@/components/approval-context';
import AccessRequestsPage from './AccessRequestsPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

it('confirms the saved grant expiry and links to the reviewed request after it leaves the queue', async () => {
  resetApiMocks();
  const expiry = '2027-01-02T03:04:00Z';
  const summary = { email: 'ada@example.org', role: 'Operations', durationMinutes: 45, roleId: 'ops', justification: 'Cover shift' };
  mockApi.users.getAccessRequests.mockResolvedValueOnce([{ ...summary, id: 'r1', userId: 'u1' }]).mockResolvedValue([]);
  mockApi.users.getUserRoles.mockResolvedValue([{ id: 'ops', assignedUntil: expiry }]);
  mockApi.users.reviewAccessRequest.mockResolvedValue(undefined);
  mockApi.roles.getRole.mockResolvedValue({ permissions: ['groups:read', 'missing:name'] });
  mockApi.roles.getPlatformPermissionCatalog.mockResolvedValue({ items: [{ permission: 'groups:read', displayName: 'Read Groups' }] });
  renderManagementWeb(<AccessRequestsPage />, { auth: makeAuth() });
  const inspect = await screen.findByRole('button', { name: 'Inspect role permissions for ada@example.org' });
  const review = screen.getByRole('button', { name: 'Review approval of Operations for ada@example.org, 45 minutes' });
  const reason = screen.getByText('Cover shift');
  expect(reason.parentElement).toHaveTextContent('Reason Cover shift');
  expect(screen.getByText('Operations · 45 minutes').compareDocumentPosition(reason)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
  expect(reason.compareDocumentPosition(inspect)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
  expect(inspect.compareDocumentPosition(screen.getByRole('button', { name: /^Deny/ }))).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
  expect(inspect.compareDocumentPosition(review)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
  await userEvent.click(inspect);
  expect(screen.getByRole('heading', { name: 'Operations permissions for ada@example.org' })).toBeVisible();
  expect(await screen.findByText('groups:read')).toBeVisible();
  expect(await screen.findByText('Read Groups')).toBeVisible();
  expect(screen.getByText('Name unavailable')).toBeVisible();
  expect(screen.getByText('missing:name')).toBeVisible();
  expect(screen.getByText('ada@example.org')).toBeVisible();
  expect(mockApi.roles.getRole).toHaveBeenCalledWith('ops');
  expect(screen.getByRole('heading', { level: 2, name: 'ada@example.org' })).toBeVisible();
  expect(screen.getByText('Operations · 45 minutes')).toBeVisible();
  expect(screen.getByRole('region', { name: 'Operations for ada@example.org, 45 minutes' })).toBeVisible();
  await userEvent.click(review);
  expect(await screen.findByText(`Expires ${formatDateTime(expiry)}`)).toBeVisible();
  expect(mockApi.users.reviewAccessRequest).toHaveBeenCalledWith('r1', 'approve', summary);
  expect(screen.getByText('ada@example.org · Operations')).toBeVisible();
  expect(screen.getByText('No pending requests.')).toBeVisible();
  expect(screen.getByRole('status')).toHaveFocus();
  expect(screen.getByRole('link', { name: 'View request audit' })).toHaveAttribute('href', '/audit-entries?entityId=r1');
});

it('distinguishes repeated decisions and retries only the expiry read', async () => {
  resetApiMocks();
  const request = { id: 'r1', userId: 'u1', roleId: 'ops', role: 'Operations', email: 'ada@example.org', durationMinutes: 45 };
  const other = { ...request, id: 'r2', email: 'sam@example.org' };
  mockApi.users.getAccessRequests.mockResolvedValueOnce([request, other]).mockResolvedValue([other]);
  mockApi.users.reviewAccessRequest.mockResolvedValue(undefined);
  mockApi.users.getUserRoles.mockRejectedValueOnce(new Error('Unavailable')).mockResolvedValue([{ id: 'ops', assignedUntil: '2027-01-02T03:04:00Z' }]);
  renderManagementWeb(<AccessRequestsPage />, { auth: makeAuth({ permissions: ['users:read', 'roles:read', 'roles:assign'] }) });
  expect(await screen.findByRole('button', { name: 'Deny Operations for sam@example.org, 45 minutes' })).toBeVisible();
  await userEvent.click(screen.getByRole('button', { name: 'Review approval of Operations for ada@example.org, 45 minutes' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Access granted. Expiry still needs verification.');
  const retry = screen.getByRole('button', { name: 'Retry expiry check' });
  expect(retry.compareDocumentPosition(screen.getByRole('button', { name: 'Next request' }))).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
  expect(screen.getByRole('link', { name: 'View user’s roles' })).toHaveAttribute('href', '/users/u1?tab=roles');
  expect(screen.queryByRole('link', { name: 'View request audit' })).toBeNull();
  await userEvent.click(retry);
  expect(await screen.findByText(/^Expires /)).toBeVisible();
  expect(mockApi.users.reviewAccessRequest).toHaveBeenCalledTimes(1);
});

it('keeps the receipt in the queue and moves to the next reviewable request', async () => {
  resetApiMocks();
  const rows = ['one', 'two', 'mine', 'four'].map(id => ({
    id, userId: id, email: `${id}@example.org`, role: 'Operations', durationMinutes: 45, isOwn: id === 'mine',
  }));
  mockApi.users.getAccessRequests.mockResolvedValueOnce(rows).mockResolvedValue(rows.filter(item => item.id !== 'two'));
  mockApi.users.reviewAccessRequest.mockResolvedValue(undefined);
  renderManagementWeb(<AccessRequestsPage />, { auth: makeAuth() });
  expect(await screen.findByText('4 pending · Refreshes every minute')).toBeVisible();
  await userEvent.click(screen.getByRole('button', { name: /Deny Operations for two/ }));
  const receipt = await screen.findByRole('status');
  expect(receipt).toHaveFocus();
  expect(screen.getByText('one@example.org').compareDocumentPosition(receipt)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
  expect(receipt.compareDocumentPosition(screen.getByText('mine@example.org'))).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
  expect(screen.getByText('3 pending · Refreshes every minute')).toBeVisible();
  await userEvent.click(screen.getByRole('button', { name: 'Next request' }));
  expect(screen.getByRole('link', { name: 'four@example.org' })).toHaveFocus();
});

it('narrows a long queue by email or role and keeps individual decisions with the correct request', async () => {
  resetApiMocks();
  const rows = ['one', 'two', 'three', 'four'].map(id => ({
    id, userId: id, email: `${id}@example.org`, role: id === 'four' ? 'Maintenance' : 'Operations', durationMinutes: 45,
  }));
  mockApi.users.getAccessRequests.mockResolvedValue(rows);
  const user = userEvent.setup();
  renderManagementWeb(<AccessRequestsPage />, { auth: makeAuth() });
  const search = await screen.findByRole('searchbox', { name: 'Search requests by email or role' });
  const first = screen.getByRole('link', { name: 'one@example.org' });
  expect(first).toHaveAccessibleDescription('On requester emails, use ↑ or ↓ to move.');
  act(() => first.focus());
  await user.keyboard('{ArrowDown}{ArrowDown}{ArrowUp}');
  expect(screen.getByRole('link', { name: 'two@example.org' })).toHaveFocus();
  await user.type(search, 'operations');
  act(() => first.focus());
  await user.keyboard('{ArrowDown}{ArrowDown}{ArrowDown}');
  expect(screen.getByRole('link', { name: 'three@example.org' })).toHaveFocus();
  expect(mockApi.users.reviewAccessRequest).not.toHaveBeenCalled();
  await user.clear(search);
  await user.type(search, 'ONE@');
  expect(screen.getByText('1 of 4 pending · Refreshes every minute')).toBeVisible();
  expect(first).not.toHaveAttribute('aria-describedby');
  expect(screen.getByRole('link')).toHaveTextContent('one@example.org');
  await user.type(search, 'no-match');
  expect(screen.getByText('No requests match your search.')).toBeVisible();
  expect(screen.queryByRole('button', { name: /^Deny/ })).toBeNull();
  await user.clear(search);
  await user.type(search, 'maint');
  expect(screen.getByRole('link')).toHaveTextContent('four@example.org');
  expect(mockApi.users.getAccessRequests).toHaveBeenCalledOnce();
  await user.click(screen.getByRole('button', { name: /^Deny/ }));
  expect(mockApi.users.reviewAccessRequest).toHaveBeenCalledWith('four', 'deny', expect.objectContaining({ role: 'Maintenance' }));
});

it('resumes at a refreshed pending request without submitting a decision', async () => {
  resetApiMocks();
  mockApi.users.getAccessRequests.mockResolvedValue(['ada', 'sam'].map(id => ({
    id, email: `${id}@example.org`, role: 'Operations', durationMinutes: 45,
  })));
  renderManagementWeb(<AccessRequestsPage />, { auth: makeAuth(), initialEntries: ['/access-requests?request=sam'] });
  expect(await screen.findByRole('link', { name: 'sam@example.org' })).toHaveFocus();
  expect(mockApi.users.reviewAccessRequest).not.toHaveBeenCalled();
});

it('allows decisions when the browser catches up to the issuer clock and still expires on time', async () => {
  resetApiMocks();
  mockApi.users.getAccessRequests.mockResolvedValue([{ id: 'ada', email: 'ada@example.org', role: 'Operations', durationMinutes: 45 }]);
  vi.useFakeTimers();
  try {
    vi.setSystemTime(new Date('2026-01-01T12:00:00Z'));
    const approval = { authenticatedAt: Date.now() / 1000 + 3, controls: null, reauthenticate: vi.fn(), register: vi.fn() };
    renderManagementWeb(<ApprovalContext.Provider value={approval}><AccessRequestsPage /></ApprovalContext.Provider>, { auth: makeAuth() });
    await act(() => vi.advanceTimersByTimeAsync(2999));
    expect(screen.getByRole('button', { name: 'Sign in again' })).toBeVisible();
    expect(screen.queryByRole('button', { name: /^Review approval/ })).toBeNull();
    await act(() => vi.advanceTimersByTimeAsync(1));
    expect(screen.getByRole('button', { name: /^Review approval/ })).toBeEnabled();
    await act(() => vi.advanceTimersByTimeAsync(300_000));
    expect(screen.queryByRole('button', { name: /^Review approval/ })).toBeNull();
    expect(approval.reauthenticate).not.toHaveBeenCalled();
    expect(mockApi.users.reviewAccessRequest).not.toHaveBeenCalled();
  } finally {
    vi.useRealTimers();
  }
});

it('replaces decisions with sign-in when the five-minute window expires', async () => {
  resetApiMocks();
  mockApi.users.getAccessRequests.mockResolvedValue(['ada', 'sam'].map(id => ({
    id, email: `${id}@example.org`, role: 'Operations', durationMinutes: 45,
  })));
  const reauthenticate = vi.fn();
  vi.useFakeTimers();
  try {
    const approval = { authenticatedAt: Math.floor(Date.now() / 1000) - 298, controls: null, reauthenticate, register: vi.fn() };
    renderManagementWeb(<ApprovalContext.Provider value={approval}><AccessRequestsPage /></ApprovalContext.Provider>, { auth: makeAuth() });
    await act(() => vi.advanceTimersByTimeAsync(100));
    expect(screen.getByText('Approval sign-in · Less than a minute left')).toBeVisible();
    expect(screen.getByText(/After five minutes, sign in again/)).toBeVisible();
    expect(screen.getAllByRole('button', { name: /^Review approval/ })).toHaveLength(2);
    act(() => screen.getAllByRole('button', { name: /^Review approval/ })[1].focus());
    await act(() => vi.advanceTimersByTimeAsync(2000));
    expect(screen.queryByRole('button', { name: /^Review approval|^Deny/ })).toBeNull();
    expect(screen.getByRole('button', { name: 'Sign in again' })).toHaveFocus();
    expect(screen.getByRole('button', { name: 'Sign in again' }).closest('[aria-live="polite"]')).not.toBeNull();
    await act(async () => screen.getByRole('button', { name: 'Sign in again' }).click());
    expect(reauthenticate).toHaveBeenCalledOnce();
    expect(reauthenticate).toHaveBeenCalledWith('sam');
    expect(mockApi.users.reviewAccessRequest).not.toHaveBeenCalled();
  } finally {
    vi.useRealTimers();
  }
});
