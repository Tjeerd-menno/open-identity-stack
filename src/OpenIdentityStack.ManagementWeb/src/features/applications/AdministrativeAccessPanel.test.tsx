import { act, fireEvent, screen, waitFor } from '@testing-library/react';
import { ApprovalContext } from '@/components/approval-context';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { renderManagementWeb } from '@/test/render';
import { AdministrativeAccessPanel } from './AdministrativeAccessPanel';

const originalFetch = globalThis.fetch;
afterEach(() => { globalThis.fetch = originalFetch; vi.useRealTimers(); });

describe('AdministrativeAccessPanel', () => {
  it('requires fresh sign-in before the first approval but keeps existing reductions available', async () => {
    const user = userEvent.setup();
    globalThis.fetch = vi.fn()
      .mockResolvedValueOnce(Response.json({ approved: false, delegatedPermissions: [], applicationPermissions: [], revision: null }))
      .mockResolvedValueOnce(Response.json({ approved: true, delegatedPermissions: [], applicationPermissions: ['users:read'], revision: 1 }));
    const stale = { authenticatedAt: 1, register: () => () => {}, controls: null, reauthenticate: vi.fn() };
    renderManagementWeb(<ApprovalContext.Provider value={stale}>
      <AdministrativeAccessPanel applicationId="new" canWrite canReadCatalog />
    </ApprovalContext.Provider>);
    expect(await screen.findByText(/Sign in before entering permissions/)).toBeVisible();
    expect(screen.getByLabelText('Machine permission ceiling')).toHaveAttribute('readonly');
    expect(screen.queryByRole('combobox')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Request administrative approval' })).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Sign in again' }));
    expect(screen.getByText(/Signing in discards unsaved changes/)).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Continue to sign-in' }));
    expect(stale.reauthenticate).toHaveBeenCalledOnce();
    expect(globalThis.fetch).toHaveBeenCalledOnce();
    renderManagementWeb(<ApprovalContext.Provider value={stale}>
      <AdministrativeAccessPanel applicationId="existing" canWrite />
    </ApprovalContext.Provider>);
    await user.clear(await screen.findByDisplayValue('users:read'));
    expect(screen.getByRole('button', { name: 'Withdraw administrative access' })).toBeEnabled();
  });

  it('compares each ceiling independently and permits wildcard reductions after expiry', async () => {
    globalThis.fetch = vi.fn().mockResolvedValueOnce(Response.json({
      approved: true, delegatedPermissions: ['users:*'], applicationPermissions: [], revision: 1,
    }));
    const stale = { authenticatedAt: 1, register: () => () => {}, controls: null, reauthenticate: vi.fn() };
    renderManagementWeb(<ApprovalContext.Provider value={stale}>
      <AdministrativeAccessPanel applicationId="app" canWrite />
    </ApprovalContext.Provider>);
    const delegated = await screen.findByDisplayValue('users:*');
    const machine = screen.getByLabelText('Machine permission ceiling');
    const save = screen.getByRole('button', { name: 'Save administrative access' });
    fireEvent.change(delegated, { target: { value: 'USERS:read' } });
    expect(save).toBeEnabled();
    fireEvent.change(machine, { target: { value: 'users:read' } });
    expect(screen.getByText(/Sign in again to increase Machine access/)).toBeVisible();
    expect(save).toBeDisabled();
    fireEvent.change(delegated, { target: { value: '*' } });
    expect(screen.getByText(/increase Delegated and Machine access/)).toBeVisible();
    fireEvent.change(machine, { target: { value: '' } });
    expect(screen.getByText(/increase Delegated access/)).toBeVisible();
    expect(save).toBeDisabled();
    expect(globalThis.fetch).toHaveBeenCalledOnce();
  });

  it('pauses an increase at expiry but accepts a narrower machine grant', async () => {
    vi.useFakeTimers();
    globalThis.fetch = vi.fn().mockResolvedValueOnce(Response.json({
      approved: true, delegatedPermissions: [], applicationPermissions: ['*'], revision: 1,
    }));
    const fresh = { authenticatedAt: Date.now() / 1000 - 298, register: () => () => {}, controls: null, reauthenticate: vi.fn() };
    renderManagementWeb(<ApprovalContext.Provider value={fresh}>
      <AdministrativeAccessPanel applicationId="app" canWrite />
    </ApprovalContext.Provider>);
    await act(() => vi.advanceTimersByTimeAsync(100));
    const delegated = screen.getByLabelText('Delegated permission ceiling');
    const save = screen.getByRole('button', { name: 'Save administrative access' });
    fireEvent.change(delegated, { target: { value: 'users:read' } });
    expect(screen.getByText(/Delegated access increases/)).toBeVisible();
    expect(save).toBeEnabled();
    await act(() => vi.advanceTimersByTimeAsync(1000));
    await act(() => vi.advanceTimersByTimeAsync(1000));
    expect(screen.getByText(/Sign in again to increase Delegated access/)).toBeVisible();
    expect(save).toBeDisabled();
    fireEvent.change(delegated, { target: { value: '' } });
    fireEvent.change(screen.getByLabelText('Machine permission ceiling'), { target: { value: 'users:read' } });
    expect(save).toBeEnabled();
  });

  it('offers early sign-in before the first field and keeps the expired draft visible', async () => {
    vi.useFakeTimers();
    globalThis.fetch = vi.fn().mockResolvedValueOnce(Response.json({
      approved: false, delegatedPermissions: [], applicationPermissions: [], revision: null,
    }));
    const fresh = { authenticatedAt: Date.now() / 1000 - 298, register: () => () => {}, controls: null, reauthenticate: vi.fn() };
    renderManagementWeb(<ApprovalContext.Provider value={fresh}>
      <AdministrativeAccessPanel applicationId="new" canWrite />
    </ApprovalContext.Provider>);
    await act(() => vi.advanceTimersByTimeAsync(100));
    const field = screen.getByLabelText('Delegated permission ceiling');
    const timer = screen.getByRole('timer');
    expect(timer.compareDocumentPosition(field) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(timer).toHaveTextContent('0:02 left');
    expect(screen.getByText(/Sign in again for five minutes/)).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Sign in again' }));
    fireEvent.click(screen.getByRole('button', { name: 'Keep editing' }));
    expect(fresh.reauthenticate).not.toHaveBeenCalled();
    fireEvent.change(field, { target: { value: 'users:read' } });
    await act(() => vi.advanceTimersByTimeAsync(1000));
    expect(screen.getByRole('timer')).toHaveTextContent('0:01 left');
    expect(screen.getByRole('button', { name: 'Request administrative approval' })).toBeEnabled();
    await act(() => vi.advanceTimersByTimeAsync(2000));
    expect(screen.getByText(/Approval sign-in expired/)).toBeVisible();
    expect(field).toHaveAttribute('readonly');
    expect(field).toHaveValue('users:read');
    expect(screen.queryByRole('button', { name: 'Request administrative approval' })).toBeNull();
  });

  it('shows an unapproved client and submits separate reviewed ceilings', async () => {
    const fetchMock = vi.fn().mockImplementation(async (_url, options) => new Response(JSON.stringify(
      options?.method === 'PUT'
        ? { approved: true, delegatedPermissions: ['users:read'], applicationPermissions: [], revision: 1 }
        : { approved: false, delegatedPermissions: [], applicationPermissions: [], revision: null }
    ), { status: 200 }));
    globalThis.fetch = fetchMock;
    const user = userEvent.setup();
    renderManagementWeb(<AdministrativeAccessPanel applicationId="client-one" canWrite />);
    expect(await screen.findByText('Not approved')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Request administrative approval' })).toBeDisabled();
    await user.type(screen.getByLabelText('Delegated permission ceiling'), 'users:read');
    await user.click(screen.getByRole('button', { name: 'Request administrative approval' }));
    expect(await screen.findByText('Delegated added · users:read')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Save administrative access' })).toBeDisabled();
    await waitFor(() => expect(fetchMock.mock.calls.some(call => call[1]?.method === 'PUT')).toBe(true));
    const request = fetchMock.mock.calls.find(call => call[1]?.method === 'PUT')!;
    expect(request[0]).toContain('/api/admin/applications/client-one/administrative-access');
    expect(JSON.parse(request[1].body)).toEqual({ delegatedPermissions: ['users:read'], applicationPermissions: [], expectedRevision: null });
  });

  it('ignores formatting, reports changes even when still approved, and distinguishes withdrawal', async () => {
    const user = userEvent.setup();
    globalThis.fetch = vi.fn()
      .mockResolvedValueOnce(Response.json({ approved: true, delegatedPermissions: ['users:read', 'roles:read'], applicationPermissions: [], revision: 1 }))
      .mockResolvedValueOnce(Response.json({ approved: true, delegatedPermissions: ['roles:read'], applicationPermissions: [], revision: 2 }))
      .mockResolvedValueOnce(Response.json({ approved: false, delegatedPermissions: [], applicationPermissions: [], revision: 3 }));
    renderManagementWeb(<AdministrativeAccessPanel applicationId="app" clientId="Orders" canWrite />);
    const delegated = await screen.findByLabelText('Delegated permission ceiling');
    await user.clear(delegated);
    await user.paste('roles:read, USERS:READ, users:read');
    expect(screen.getByRole('button', { name: 'Save administrative access' })).toBeDisabled();
    await user.clear(delegated);
    await user.paste('roles:read');
    await user.click(screen.getByRole('button', { name: 'Save administrative access' }));
    const result = await screen.findByText('Delegated removed · users:read');
    expect(screen.getByText(/Administrative access saved for/)).toHaveFocus();
    expect(result.closest('[role="status"]')).toHaveTextContent('Administrative access saved for Orders · Revision 2');
    await user.clear(screen.getByLabelText('Delegated permission ceiling'));
    await user.click(screen.getByRole('button', { name: 'Withdraw administrative access' }));
    const withdrawal = await screen.findByText('Delegated removed · roles:read');
    expect(withdrawal.closest('[role="status"]')).toHaveTextContent('Administrative access withdrawn for Orders · Revision 3');
    expect(screen.getByRole('button', { name: 'Request administrative approval' })).toBeDisabled();
  });

  it('retries the grant request for the same application without offering edits to a reader', async () => {
    const user = userEvent.setup();
    globalThis.fetch = vi.fn().mockResolvedValueOnce(Response.json({}, { status: 503 }))
      .mockResolvedValueOnce(Response.json({ approved: false, delegatedPermissions: [], applicationPermissions: [], revision: null }));
    renderManagementWeb(<AdministrativeAccessPanel applicationId="orders" canWrite={false} />);
    await user.click(await screen.findByRole('button', { name: 'Retry' }));
    expect(await screen.findByLabelText('Delegated permission ceiling')).toHaveAttribute('readonly');
    expect(screen.getByLabelText('Machine permission ceiling')).toBeEnabled();
    expect(screen.queryByText(/Separate permission keys/)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Request administrative approval' })).toBeNull();
    expect(vi.mocked(globalThis.fetch).mock.calls[1][0]).toContain('/api/admin/applications/orders/administrative-access');
  });

  it('shows a denied approval and preserves the proposed ceiling for review', async () => {
    globalThis.fetch = vi.fn().mockImplementation(async (_url, options) => options?.method === 'PUT'
      ? new Response(JSON.stringify({ detail: 'Current unrestricted administrative authority is required.' }), { status: 403 })
      : new Response(JSON.stringify({ approved: false, delegatedPermissions: [], applicationPermissions: [], revision: null }), { status: 200 }));
    const user = userEvent.setup();
    renderManagementWeb(<AdministrativeAccessPanel applicationId="client-two" canWrite />);
    await screen.findByText('Not approved');
    await user.type(screen.getByLabelText('Machine permission ceiling'), 'audit-logs:read');
    await user.click(screen.getByRole('button', { name: 'Request administrative approval' }));
    expect(await screen.findByText('Current unrestricted administrative authority is required.')).toBeInTheDocument();
    expect(screen.getByLabelText('Machine permission ceiling')).toHaveValue('audit-logs:read');
  });
});
