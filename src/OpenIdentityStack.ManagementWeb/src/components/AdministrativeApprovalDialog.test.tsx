import { useState } from 'react';
import { Modal } from './Modal';
import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import AccessRequestsPage from '@/features/users/AccessRequestsPage';
import { AdministrativeApprovalDialog } from './AdministrativeApprovalDialog';
import { api } from '@/lib/api';

const originalFetch = globalThis.fetch;
afterEach(() => { globalThis.fetch = originalFetch; });

describe('AdministrativeApprovalDialog', () => {
  it('lets reviewers cancel a named temporary grant and sends acknowledgement only after confirmation', async () => {
    const user = userEvent.setup();
    const item = { id: 'r1', userId: 'u1', roleId: 'ops', role: 'Operations', email: 'ada@example.org', durationMinutes: 45, justification: 'Cover shift' };
    const approvals: (string | null)[] = [];
    globalThis.fetch = vi.fn(async (url: RequestInfo | URL, init?: RequestInit) => {
      if (String(url).endsWith('/access-requests')) return Response.json(approvals.includes('acknowledge') ? [] : [item]);
      if (String(url).endsWith('/roles/ops')) return Response.json({ id: 'ops', permissions: ['users:read'] });
      if (String(url).endsWith('/permissions/platform')) return Response.json({ items: [{ permission: 'users:read', displayName: 'Read users' }] });
      if (String(url).endsWith('/users/u1/roles')) return Response.json({ roles: [{ id: 'ops', assignedUntil: '2027-01-02T03:04:00Z' }] });
      if (!String(url).endsWith('/access-requests/r1/approve')) throw new Error('Unexpected request');
      const approval = new Headers(init?.headers).get('X-OIS-Administrative-Approval');
      approvals.push(approval);
      return approval === 'acknowledge' ? new Response(null, { status: 204 })
        : Response.json({ errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired' }, { status: 403 });
    });
    renderManagementWeb(
      <AdministrativeApprovalDialog authenticatedAt={Date.now() / 1000} onReauthenticate={vi.fn()}>
        <AccessRequestsPage />
      </AdministrativeApprovalDialog>, { auth: makeAuth() });
    const name = 'Review approval of Operations for ada@example.org, 45 minutes';
    await user.click(await screen.findByRole('button', { name: /Inspect role/ }));
    expect(await screen.findByText('Read users')).toBeVisible();
    await user.click(await screen.findByRole('button', { name }));
    const review = within(await screen.findByRole('dialog', { name: 'Grant temporary access' }));
    const opener = screen.getByText('Reviewing…').closest('button');
    expect(opener).toBeDisabled();
    expect(opener).not.toHaveAttribute('data-loading');
    expect(review.getByText('Cover shift')).toBeVisible();
    expect(review.getByText('Cover shift').parentElement).toHaveTextContent('Reason Cover shift');
    expect(await review.findByText('Read users')).toBeVisible();
    expect(review.getByText('users:read')).toBeVisible();
    expect(review.getByRole('checkbox', { name: 'I understand that access starts on approval and expires automatically.' })).toBeVisible();
    expect(await screen.findByText('ada@example.org requested Operations for 45 minutes.')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Grant temporary access' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByText('Decision not confirmed')).toBeVisible();
    expect(approvals).toEqual([null]);
    await user.click(screen.getByRole('button', { name }));
    await waitFor(() => expect(screen.getByRole('checkbox')).toBeEnabled());
    await user.click(screen.getByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: 'Grant temporary access' }));
    expect(await screen.findByText('Temporary access granted')).toBeVisible();
    expect(approvals).toEqual([null, null, 'acknowledge']);
  });

  it('only enables grant after loading the requested role, including after a failed retry', async () => {
    const user = userEvent.setup();
    let fail!: (response: Response) => void;
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(Response.json({ errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired' }, { status: 403 }))
      .mockReturnValueOnce(new Promise<Response>(resolve => { fail = resolve; }))
      .mockResolvedValueOnce(Response.json({ id: 'other', permissions: [] }))
      .mockResolvedValueOnce(Response.json({ id: 'ops' }))
      .mockResolvedValueOnce(Response.json({ id: 'ops', permissions: [] }));
    globalThis.fetch = fetchMock;
    renderManagementWeb(<AdministrativeApprovalDialog onReauthenticate={vi.fn()} />, { auth: makeAuth() });
    let pending!: Promise<unknown>;
    await act(async () => {
      pending = api.users.reviewAccessRequest('r1', 'approve', {
        email: 'ada@example.org', role: 'Operations', roleId: 'ops', durationMinutes: 45,
      }).catch(error => error);
    });
    expect(await screen.findByText('Loading permissions…')).toBeVisible();
    const grant = screen.getByRole('button', { name: 'Grant temporary access' });
    expect(screen.getByRole('checkbox')).toBeDisabled();
    expect(grant).toBeDisabled();
    await act(() => fail(new Response(null, { status: 503 })));
    expect(await screen.findByText('Permissions unavailable.')).toBeVisible();
    for (let attempt = 0; attempt < 2; attempt++) {
      await user.click(screen.getByRole('button', { name: 'Retry' }));
      expect(await screen.findByText('Permissions unavailable.')).toBeVisible();
      expect(screen.getByRole('checkbox')).toBeDisabled();
      expect(grant).toBeDisabled();
    }
    await user.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('No platform permissions.')).toBeVisible();
    expect(grant).toBeDisabled();
    await user.click(screen.getByRole('checkbox'));
    expect(grant).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await pending).toMatchObject({ status: 403 });
    expect(fetchMock).toHaveBeenCalledTimes(5);
  });

  it('keeps denial available when the selected role cannot be read', async () => {
    const user = userEvent.setup();
    globalThis.fetch = vi.fn()
      .mockResolvedValueOnce(Response.json({ errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired' }, { status: 403 }))
      .mockResolvedValueOnce(new Response(null, { status: 503 }));
    renderManagementWeb(<AdministrativeApprovalDialog onReauthenticate={vi.fn()} />, { auth: makeAuth() });
    let pending!: Promise<unknown>;
    await act(async () => {
      pending = api.users.reviewAccessRequest('r1', 'deny', {
        email: 'ada@example.org', role: 'Operations', roleId: 'ops', durationMinutes: 45,
      }).catch(error => error);
    });
    expect(await screen.findByText('Permissions unavailable.')).toBeVisible();
    await user.click(screen.getByRole('checkbox'));
    expect(screen.getByRole('button', { name: 'Deny access' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await pending).toMatchObject({ status: 403 });
  });

  it('expires inside review and signs in with the request ID without replaying a checked grant', async () => {
    const reauthenticate = vi.fn().mockResolvedValue(undefined);
    const fetchMock = vi.fn().mockResolvedValue(Response.json({
      errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired',
    }, { status: 403 }));
    globalThis.fetch = fetchMock;
    vi.useFakeTimers();
    try {
      renderManagementWeb(<AdministrativeApprovalDialog authenticatedAt={Date.now() / 1000 - 298} onReauthenticate={reauthenticate} />,
        { auth: makeAuth({ permissions: ['users:read'] }) });
      let pending!: Promise<unknown>;
      await act(async () => {
        pending = api.users.reviewAccessRequest('r1', 'approve', {
          email: 'ada@example.org', role: 'Operations', roleId: 'ops', durationMinutes: 45,
        }).catch(error => error);
      });
      await act(() => vi.advanceTimersByTimeAsync(200));
      const dialog = within(screen.getByRole('dialog'));
      expect(dialog.getByText(/Approval sign-in · Less than a minute left/)).toBeVisible();
      act(() => {
        dialog.getByRole('checkbox').focus();
        dialog.getByRole('checkbox').click();
      });
      expect(dialog.getByRole('button', { name: 'Grant temporary access' })).toBeEnabled();
      await act(() => vi.advanceTimersByTimeAsync(2000));
      expect(dialog.queryByRole('checkbox')).toBeNull();
      expect(dialog.queryByRole('button', { name: 'Grant temporary access' })).toBeNull();
      expect(dialog.getByRole('alert')).toHaveTextContent('Approval sign-in expired');
      expect(dialog.getByRole('button', { name: 'Sign in again' })).toHaveFocus();
      await act(async () => dialog.getByRole('button', { name: 'Sign in again' }).click());
      expect(await pending).toMatchObject({ status: 403 });
      expect(reauthenticate).toHaveBeenCalledWith('r1');
      expect(fetchMock).toHaveBeenCalledOnce();
    } finally { vi.useRealTimers(); }
  });

  it('names the denial and its outcome without reading restricted roles or sending review context', async () => {
    const user = userEvent.setup();
    const fetchMock = vi.fn().mockResolvedValue(Response.json({
      errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired',
    }, { status: 403 }));
    globalThis.fetch = fetchMock;
    renderManagementWeb(<AdministrativeApprovalDialog onReauthenticate={vi.fn()} />, {
      auth: makeAuth({ permissions: ['users:read'] }),
    });
    let pending!: Promise<unknown>;
    await act(async () => {
      pending = api.users.reviewAccessRequest('r1', 'deny', {
        email: 'ada@example.org', role: 'Operations', roleId: 'ops', durationMinutes: 45, justification: 'Cover shift',
      }).catch(error => error);
    });
    const dialog = within(await screen.findByRole('dialog', { name: 'Deny access' }));
    expect(dialog.getByRole('checkbox', { name: 'I understand that this request will close without granting access.' })).toBeVisible();
    expect(dialog.getByText('Cover shift')).toBeVisible();
    expect(dialog.queryByText('Requested permissions')).toBeNull();
    expect(dialog.getByRole('button', { name: 'Deny access' })).toBeDisabled();
    await user.keyboard('{Escape}');
    expect(await pending).toMatchObject({ status: 403 });
    expect(fetchMock).toHaveBeenCalledOnce();
    expect(fetchMock.mock.calls[0][1].body).toBeUndefined();
  });

  it('resumes the request if fresh authentication is needed and never replays the decision', async () => {
    const user = userEvent.setup();
    const reauthenticate = vi.fn().mockResolvedValue(undefined);
    const fetchMock = vi.fn().mockResolvedValue(Response.json({
      errorCode: 'Forbidden.AdministrativeApproval.ReauthenticationRequired',
    }, { status: 403 }));
    globalThis.fetch = fetchMock;
    renderManagementWeb(<AdministrativeApprovalDialog onReauthenticate={reauthenticate} />, { auth: makeAuth() });
    let pending!: Promise<unknown>;
    await act(async () => { pending = api.users.reviewAccessRequest('r2', 'deny').catch(error => error); });
    expect(await screen.findByText('If you confirm, this request will close without granting access.')).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Sign in again' }));
    expect(await pending).toMatchObject({ status: 403 });
    expect(reauthenticate).toHaveBeenCalledWith('r2');
    expect(fetchMock).toHaveBeenCalledOnce();
  });

  it('distinguishes delegated and machine access for the selected application', async () => {
    const user = userEvent.setup();
    globalThis.fetch = vi.fn().mockResolvedValue(new Response(JSON.stringify({
      errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired',
    }), { status: 403 }));
    renderManagementWeb(<AdministrativeApprovalDialog onReauthenticate={vi.fn()} />, { auth: makeAuth() });
    let pending!: Promise<unknown>;
    await act(async () => {
      pending = api.administrativeAccess.save('inventory', {
        delegatedPermissions: ['users:read'], applicationPermissions: ['roles:read'], expectedRevision: null,
      }).catch(error => error);
    });
    expect(await screen.findByText(/Application inventory.*Delegated permissions · users:read.*Machine permissions · roles:read/)).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await pending).toMatchObject({ status: 403 });
  });

  it('offers fresh sign-in when authentication expires during acknowledgement', async () => {
    const user = userEvent.setup();
    const reauthenticate = vi.fn().mockResolvedValue(undefined);
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(new Response(JSON.stringify({ errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired' }), { status: 403 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ errorCode: 'Forbidden.AdministrativeApproval.ReauthenticationRequired' }), { status: 403 }));
    globalThis.fetch = fetchMock;
    renderManagementWeb(<AdministrativeApprovalDialog onReauthenticate={reauthenticate} />, { auth: makeAuth() });
    let pending!: Promise<unknown>;
    await act(async () => { pending = api.users.assignUserRole('user', 'role').catch(error => error); });
    await user.click(await screen.findByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: 'Assign permanent role' }));
    await user.click(await screen.findByRole('button', { name: 'Sign in again' }));
    expect(await pending).toMatchObject({ status: 403 });
    expect(reauthenticate).toHaveBeenCalledOnce();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('describes administrative approval and requires acknowledgement', async () => {
    const user = userEvent.setup();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(new Response(JSON.stringify({ errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired' }), { status: 403 }))
      .mockResolvedValueOnce(new Response(null, { status: 204 }));
    globalThis.fetch = fetchMock;
    renderManagementWeb(<AdministrativeApprovalDialog onReauthenticate={vi.fn()} />, { auth: makeAuth() });
    let pending!: Promise<unknown>;
    await act(async () => { pending = api.users.assignUserRole('user', 'role', { user: 'Ada (ada@example.org)', role: 'Operator' }); });
    expect(await screen.findByRole('dialog', { name: 'Assign permanent role' })).toBeVisible();
    expect(screen.getByText('Grant Operator (role) to Ada (ada@example.org) (user) with no expiry.')).toBeVisible();
    expect(screen.getByRole('button', { name: 'Assign permanent role' })).toBeDisabled();
    await user.click(screen.getByRole('checkbox', { name: 'I acknowledge the effects of this operation.' }));
    await user.click(screen.getByRole('button', { name: 'Assign permanent role' }));
    await pending;
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(new Headers(fetchMock.mock.calls[1][1].headers).get('X-OIS-Administrative-Approval')).toBe('acknowledge');
  });

  it('cancels without resubmitting the operation', async () => {
    const user = userEvent.setup();
    const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({
      errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired',
    }), { status: 403 }));
    globalThis.fetch = fetchMock;
    renderManagementWeb(<AdministrativeApprovalDialog onReauthenticate={vi.fn()} />, { auth: makeAuth() });
    let pending!: Promise<unknown>;
    await act(async () => { pending = api.users.assignUserRole('user', 'role').catch(error => error); });
    await user.click(await screen.findByRole('button', { name: 'Cancel' }));
    expect(await pending).toMatchObject({ status: 403 });
    expect(fetchMock).toHaveBeenCalledOnce();
  });

  it('requests fresh sign-in without replaying an expired approval attempt', async () => {
    const user = userEvent.setup();
    const reauthenticate = vi.fn().mockRejectedValueOnce(new Error('Offline')).mockResolvedValue(undefined);
    const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({
      errorCode: 'Forbidden.AdministrativeApproval.ReauthenticationRequired',
    }), { status: 403 }));
    globalThis.fetch = fetchMock;
    renderManagementWeb(<AdministrativeApprovalDialog onReauthenticate={reauthenticate} />, { auth: makeAuth() });
    let pending!: Promise<unknown>;
    await act(async () => { pending = api.users.assignUserRole('user', 'role').catch(error => error); });
    await user.click(await screen.findByRole('button', { name: 'Sign in again' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not start sign-in');
    expect(screen.getByRole('dialog')).toBeVisible();
    await user.click(screen.getByRole('button', { name: 'Sign in again' }));
    await pending;
    expect(reauthenticate).toHaveBeenCalledTimes(2);
    expect(fetchMock).toHaveBeenCalledOnce();
  });
});

it('keeps approval inside the current dialog and preserves the form on cancellation', async () => {
  const user = userEvent.setup();
  const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({
    errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired',
  }), { status: 403 }));
  globalThis.fetch = fetchMock;
  renderManagementWeb(
    <AdministrativeApprovalDialog onReauthenticate={vi.fn()}>
      <Modal opened title="Assign role" onClose={vi.fn()}>
        <input aria-label="Role" defaultValue="Reviewer" />
      </Modal>
    </AdministrativeApprovalDialog>, { auth: makeAuth() }
  );
  let pending!: Promise<unknown>;
  await act(async () => { pending = api.users.assignUserRole('user', 'role').catch(error => error); });
  await waitFor(() => expect(screen.getByRole('checkbox')).toHaveFocus());
  expect(screen.getAllByRole('dialog')).toHaveLength(1);
  expect(screen.getByRole('button', { name: 'Assign permanent role' })).toBeDisabled();
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(await pending).toMatchObject({ status: 403 });
  expect(screen.getByLabelText('Role')).toHaveValue('Reviewer');
  expect(fetchMock).toHaveBeenCalledOnce();
});

it('cancels the pending operation when its parent dialog closes', async () => {
  const user = userEvent.setup();
  const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({
    errorCode: 'Forbidden.AdministrativeApproval.AcknowledgementRequired',
  }), { status: 403 }));
  globalThis.fetch = fetchMock;
  renderManagementWeb(
    <AdministrativeApprovalDialog onReauthenticate={vi.fn()}>
      <DismissibleDialog />
    </AdministrativeApprovalDialog>, { auth: makeAuth() }
  );
  let pending!: Promise<unknown>;
  await act(async () => { pending = api.users.assignUserRole('user', 'role').catch(error => error); });
  await user.click(await screen.findByRole('checkbox'));
  await user.keyboard('{Escape}');
  expect(await pending).toMatchObject({ status: 403 });
  expect(fetchMock).toHaveBeenCalledOnce();
});

function DismissibleDialog() {
  const [opened, setOpened] = useState(true);
  return <Modal opened={opened} onClose={() => setOpened(false)} title="Assign role">Reviewer</Modal>;
}
