import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { AppRoutes } from './AppRoutes';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithStringError);
beforeEach(() => {
  resetApiMocks();
  mockApi.users.getUsers.mockResolvedValue(page([]));
  mockApi.applications.getApplications.mockResolvedValue(page([]));
  mockApi.sessions.getSessions.mockResolvedValue(page([]));
  mockApi.providers.getProviders.mockResolvedValue([]);
  mockApi.audit.getAuditEntries.mockResolvedValue(page([]));
});

it('saves email recipients without resending the stored password and tests the saved revision', async () => {
  const user = userEvent.setup();
  const settings = { revision: 'v1', enabled: false, host: 'smtp.example.test', port: 587, from: 'sender@example.test',
    username: 'operator', hasPassword: true, administrators: ['old@example.test'],
    reviewUrl: 'https://admin.example.test/access-requests', accountUrl: 'https://login.example.test/Account/AccessRequests' };
  const updated = { ...settings, administrators: ['new@example.test'] };
  mockApi.settings.getEmailSettings.mockResolvedValue(settings);
  mockApi.settings.saveEmailSettings.mockResolvedValue({ ...updated, revision: 'v2' });
  mockApi.settings.sendTestEmail.mockResolvedValue(undefined);
  const auth = makeAuth({ permissions: ['system:settings'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/settings/email'] });
  expect(await screen.findByLabelText('SMTP password')).toHaveValue('');
  await user.click(screen.getByRole('button', { name: 'Add recipient' }));
  await user.type(screen.getByLabelText(/Recipient 2/), 'new@example.test');
  await user.click(screen.getByRole('button', { name: 'Remove recipient 1' }));
  expect(screen.getByRole('button', { name: 'Send test email' })).toBeDisabled();
  await user.click(screen.getByRole('button', { name: 'Save settings' }));
  expect(screen.getByLabelText(/Recipient 1/)).toHaveValue('new@example.test');
  expect(mockApi.settings.saveEmailSettings).toHaveBeenCalledWith(updated, undefined);
  await user.click(screen.getByRole('button', { name: 'Send test email' }));
  expect(await screen.findByText(/relay accepted a test email/)).toBeInTheDocument();
  expect(mockApi.settings.sendTestEmail).toHaveBeenCalledWith('v2', 'new@example.test');
});

it('filters history, inspects a delivery error and queues a retry', async () => {
  const user = userEvent.setup();
  const failed = {
    id: 'delivery-1', requestId: 'request-1', kind: 'New request', recipient: 'review@example.test',
    status: 'failed', failures: 2, queuedAt: new Date().toISOString(), lastAttemptAt: new Date().toISOString(),
    sentAt: null, nextRetryAt: new Date().toISOString(), lastError: 'The relay rejected the recipient.', canRetry: true,
  };
  const history = { items: [failed], total: 1, page: 1, pageSize: 25, enabled: true };
  mockApi.settings.getMailHistory.mockResolvedValue(history);
  mockApi.settings.retryMail.mockImplementation(async () => {
    mockApi.settings.getMailHistory.mockResolvedValue({ ...history, items: [], total: 0 });
  });
  const auth = makeAuth({ permissions: ['system:settings'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/settings/email/history'] });
  await user.click(await screen.findByRole('combobox', { name: 'Delivery status' }));
  await user.click(await screen.findByRole('option', { name: 'Failed' }));
  expect(mockApi.settings.getMailHistory).toHaveBeenCalledWith('failed', 1);
  await user.click(await screen.findByRole('button', { name: /Inspect New request/ }));
  expect(await screen.findByText(failed.lastError)).toBeInTheDocument();
  expect(screen.getByText('Next automatic retry')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Retry delivery' }));
  expect(await screen.findByText('No deliveries on this page.')).toBeInTheDocument();
  expect(mockApi.settings.retryMail).toHaveBeenCalledWith('delivery-1', 2);
});

it('blocks email history without settings permission', async () => {
  const auth = makeAuth({ permissions: ['system:metrics'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/settings/email/history'] });
  expect(await screen.findByText('Access denied')).toBeInTheDocument();
  expect(mockApi.settings.getMailHistory).not.toHaveBeenCalled();
});

it('previews and tests a draft before saving it', async () => {
  const user = userEvent.setup();
  const draft = { kind: 'submitted', subject: 'Review', body: 'Hello', revision: 'v1' };
  const template = { draft, defaults: { subject: 'Default', body: 'Original' }, fields: ['duration_minutes'] };
  mockApi.settings.getMailTemplates.mockResolvedValue([template]);
  mockApi.settings.getEmailSettings.mockResolvedValue({ revision: 'mail1', administrators: ['review@example.test'] });
  mockApi.settings.previewMailTemplate.mockImplementation(async value => ({
    subject: value.subject, body: value.body.replace('{{duration_minutes}}', '60'),
  }));
  mockApi.settings.testMailTemplate.mockResolvedValue(undefined);
  mockApi.settings.saveMailTemplate.mockImplementation(async value => ({ ...template, draft: { ...value, revision: 'v2' } }));
  const auth = makeAuth({ permissions: ['system:settings'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/settings/email/templates'] });
  const body = await screen.findByLabelText('Message body');
  await user.clear(body);
  await user.type(body, 'Duration ');
  await user.click(screen.getByRole('button', { name: '{{duration_minutes}}' }));
  expect(await screen.findByText('Duration 60')).toBeInTheDocument();
  const changed = { ...draft, body: 'Duration {{duration_minutes}}' };
  await user.click(screen.getByRole('button', { name: 'Send test email' }));
  expect(mockApi.settings.testMailTemplate).toHaveBeenCalledWith('mail1', 'review@example.test', changed);
  expect(mockApi.settings.saveMailTemplate).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: 'Save template' }));
  await waitFor(() => expect(mockApi.settings.saveMailTemplate).toHaveBeenCalledWith(changed));
  await user.click(screen.getByRole('button', { name: 'Restore default' }));
  expect(body).toHaveValue('Original');
  await user.click(screen.getByRole('button', { name: 'Discard edits' }));
  expect(body).toHaveValue(changed.body);
});

it('compares published wording, preserves draft edits and restores an earlier version', async () => {
  const user = userEvent.setup();
  const current = { kind: 'submitted', subject: 'Current', body: 'Review {{review_url}}', revision: 'v3' };
  const prior = { ...current, subject: 'Former', body: 'Open {{review_url}}', revision: 'v2' };
  const original = { ...prior, subject: 'Original', revision: 'v1' };
  const template = { draft: current, defaults: original, fields: ['review_url'] };
  mockApi.settings.getMailTemplates.mockResolvedValue([template]);
  mockApi.settings.getEmailSettings.mockResolvedValue({ revision: 'mail1', administrators: [] });
  mockApi.settings.previewMailTemplate.mockImplementation(async value => value);
  mockApi.settings.getMailVersions.mockResolvedValue([3, 2, 1].map(number => ({
    number, revision: `v${number}`, publishedAt: null, publishedBy: 'reviewer', restoredFrom: null,
  })));
  mockApi.settings.getMailVersion.mockImplementation(async (_, number) => [original, prior, current][number - 1]);
  mockApi.settings.restoreMailVersion.mockResolvedValue({ ...template, draft: { ...prior, revision: 'v4' } });
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions: ['system:settings'] }), initialEntries: ['/settings/email/templates'] });
  await user.type(await screen.findByLabelText('Subject'), ' edit');
  await user.click(screen.getByRole('button', { name: 'Version history' }));
  expect(await screen.findByRole('button', { name: 'Restore version 2' })).toBeDisabled();
  expect(screen.getByText('Former').tagName).toBe('DEL');
  expect(screen.getByText('Current').tagName).toBe('INS');
  await user.click(screen.getByRole('button', { name: 'Back to editor' }));
  expect(screen.getByLabelText('Subject')).toHaveValue('Current edit');
  await user.click(screen.getByRole('button', { name: 'Discard edits' }));
  await user.click(screen.getByRole('button', { name: 'Version history' }));
  await user.click(await screen.findByRole('combobox', { name: 'Earlier version' }));
  await user.click(await screen.findByRole('option', { name: /Version 1/ }));
  expect(await screen.findByText('Original')).toBeInTheDocument();
  await user.click(screen.getByRole('combobox', { name: 'Earlier version' }));
  await user.click(await screen.findByRole('option', { name: /Version 2/ }));
  await user.click(await screen.findByRole('button', { name: 'Restore version 2' }));
  expect(await screen.findByLabelText('Subject')).toHaveValue('Former');
  expect(mockApi.settings.restoreMailVersion).toHaveBeenCalledWith('submitted', 2, 'v3');
  expect(screen.getByLabelText('Message body')).toHaveValue(prior.body);
});

it('restricts email templates to settings administrators', async () => {
  const auth = makeAuth({ permissions: ['system:metrics'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/settings/email/templates'] });
  expect(await screen.findByText('Access denied')).toBeInTheDocument();
  expect(mockApi.settings.getMailTemplates).not.toHaveBeenCalled();
});

it.each(['audit-logs:read', 'application-permissions:read'])('blocks provisioning without %s', async (missing) => {
  const permissions = ['users:read', 'groups:read', 'roles:read', 'audit-logs:read', 'application-permissions:read'];
  const auth = makeAuth({ permissions: permissions.filter(key => key !== missing) });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/provisioning'] });
  expect(await screen.findByText('Access denied')).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Provisioning' })).not.toBeInTheDocument();
  expect(mockApi.provisioning.inventory).not.toHaveBeenCalled();
});

it.each([false, true])('reviews provisioning impact with apply permission %s', async (canApply) => {
  const user = userEvent.setup();
  mockApi.provisioning.inventory.mockResolvedValue({
    sources: ['staff'], targets: [{ id: 'ops', name: 'Operations' }],
    groups: [{ source: 'staff', id: '1', externalId: 'aa', displayName: 'Staff', localGroupId: 'ops', revision: 1 }],
  });
  mockApi.provisioning.history.mockResolvedValue({ events: [], lastSuccess: null });
  mockApi.provisioning.preview.mockResolvedValue({ revision: 'r1', permissions: ['roles:read'], changes: [] });
  const auth = makeAuth({ permissions: ['users:read', 'groups:read', 'roles:read', 'audit-logs:read', 'application-permissions:read', 'groups:write',
    'groups:manage-members', ...(canApply ? ['roles:assign'] : [])] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/provisioning'] });
  await user.click(await screen.findByRole('combobox', { name: 'External group' }));
  await user.click(await screen.findByText('Staff · aa'));
  await user.click(await screen.findByText('Preview impact'));
  expect(await screen.findByText('No current members.')).toBeInTheDocument();
  if (canApply) {
    await user.click(screen.getByText('Approve and apply'));
    await waitFor(() => expect(mockApi.provisioning.apply).toHaveBeenCalledWith('1', 'ops', 'r1'));
  } else {
    expect(screen.queryByText('Approve and apply')).not.toBeInTheDocument();
  }
});

it('hides email settings from metrics-only readers', async () => {
  const auth = makeAuth({ permissions: ['system:metrics'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/settings/email'] });
  expect(await screen.findByText('Access denied')).toBeInTheDocument();
  expect(mockApi.settings.getEmailSettings).not.toHaveBeenCalled();
});

it.each(['approve', 'deny'] as const)('can %s a pending request and refresh the queue', async (decision) => {
  const user = userEvent.setup();
  mockApi.users.getAccessRequests.mockResolvedValueOnce([{
    id: 'request', userId: 'user', email: 'user@example.test', roleId: 'ops', role: 'Operations',
    durationMinutes: 45, justification: 'Incident 421', requestedAt: new Date().toISOString(), isOwn: false,
  }]).mockResolvedValue([]);
  mockApi.users.reviewAccessRequest.mockResolvedValue(undefined);
  const auth = makeAuth({ permissions: ['users:read', 'roles:read', 'roles:assign'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/access-requests'] });
  expect(await screen.findByText('Incident 421')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: new RegExp(decision, 'i') }));
  expect(await screen.findByText('No pending requests.')).toBeInTheDocument();
  expect(mockApi.users.reviewAccessRequest).toHaveBeenCalledWith('request', decision);
});

it('requires all review permissions before loading private requests', async () => {
  const auth = makeAuth({ permissions: ['roles:read', 'roles:assign'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/access-requests'] });
  expect(await screen.findByText('Access denied')).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Access requests' })).not.toBeInTheDocument();
  expect(mockApi.users.getAccessRequests).not.toHaveBeenCalled();
});

it('shows aggregate health to metrics readers and limits remediation links', async () => {
  const user = userEvent.setup();
  mockApi.settings.getIdentityHealth.mockResolvedValue({
    checkedAt: new Date().toISOString(), temporaryRoles: 2,
    checks: [{ id: 'credentials', title: 'Application credentials', status: 'warning', detail: 'One expires soon.' }],
  });
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions: ['system:metrics'] }), initialEntries: ['/identity-health'] });
  expect(await screen.findByText('One expires soon.')).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Review applications' })).not.toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Refresh' }));
  expect(mockApi.settings.getIdentityHealth).toHaveBeenCalledTimes(2);
});

it('does not request identity health without metrics access', async () => {
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions: ['users:read'] }), initialEntries: ['/identity-health'] });
  const nav = await screen.findByRole('navigation', { name: /management navigation/i });
  expect(within(nav).queryByRole('link', { name: /identity health/i })).not.toBeInTheDocument();
  expect(mockApi.settings.getIdentityHealth).not.toHaveBeenCalled();
});

it.each([
  ['sessions:revoke', 'users:read', 'applications:read'],
  ['*'],
])('redirects the removed cutover route to overview without navigation (%j)', async (...permissions: string[]) => {
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions }), initialEntries: ['/security/cutover'] });
  expect(await screen.findByRole('heading', { name: 'Overview' })).toBeInTheDocument();
  const nav = screen.getByRole('navigation', { name: /management navigation/i });
  expect(within(nav).queryByRole('link', { name: 'Credential cutover' })).not.toBeInTheDocument();
  expect(within(nav).getByRole('link', { name: 'Users' })).toHaveAttribute('href', '/users');
  expect(within(nav).getByRole('link', { name: 'Applications' })).toHaveAttribute('href', '/applications');
});
