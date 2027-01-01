import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { AppRoutes } from './AppRoutes';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithStringError);
beforeEach(() => {
  resetApiMocks();
  mockApi.users.getUserRoles.mockResolvedValue([]);
  mockApi.users.getAccessRequests.mockResolvedValue([]);
  mockApi.settings.getIdentityHealth.mockResolvedValue({ checks: [], temporaryRoles: 0 });
  mockApi.settings.getHealthAlerts.mockResolvedValue({ observations: [], findings: [], deliveries: [] });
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
  expect(screen.getByLabelText(/Recipient 2/)).toHaveFocus();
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
  expect(await screen.findByText('No failed deliveries.')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Clear filter' }));
  expect(await screen.findByText('No emails sent yet.')).toBeInTheDocument();
  expect(mockApi.settings.retryMail).toHaveBeenCalledWith('delivery-1', 2);
});

it('explains unavailable manual retry without hiding the next automatic attempt', async () => {
  const now = new Date().toISOString();
  mockApi.settings.getMailHistory.mockResolvedValue({
    items: [{ id: 'm1', kind: 'Invitation', recipient: 'ada@example.test', status: 'failed',
      failures: 1, queuedAt: now, lastAttemptAt: now, requestId: null, sentAt: null, nextRetryAt: now,
      lastError: 'The relay did not respond.', canRetry: false }],
    total: 1, page: 1, pageSize: 25, enabled: true,
  });
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions: ['system:settings'] }), initialEntries: ['/settings/email/history'] });
  await userEvent.click(await screen.findByRole('button', { name: /Inspect Invitation/ }));
  expect(await screen.findByText('Manual retry is unavailable for this delivery.')).toBeVisible();
  expect(screen.getByText('Next automatic retry')).toBeVisible();
  expect(screen.getByRole('link', { name: 'Check email settings' })).toHaveAttribute('href', '/settings/email');
  expect(screen.queryByRole('button', { name: 'Retry delivery' })).toBeNull();
});

it('retains the inspected delivery when refresh moves it and verifies its current status before retry', async () => {
  const failed = { id: 'm1', kind: 'Invitation', recipient: 'ada@example.test', status: 'failed',
    failures: 1, queuedAt: new Date().toISOString(), lastAttemptAt: null, requestId: null, sentAt: null,
    nextRetryAt: null, lastError: null, canRetry: true };
  const history = { items: [failed], total: 1, page: 1, pageSize: 25, enabled: true };
  mockApi.settings.getMailHistory.mockResolvedValueOnce(history)
    .mockResolvedValueOnce({ ...history, items: [] })
    .mockResolvedValueOnce({ ...history, items: [{ ...failed, canRetry: false }] })
    .mockResolvedValue({ ...history, items: [{ ...failed, status: 'sent', canRetry: false }] });
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions: ['system:settings'] }), initialEntries: ['/settings/email/history'] });
  const refresh = await screen.findByRole('button', { name: 'Refresh' });
  await userEvent.click(await screen.findByRole('button', { name: /Inspect Invitation/ }));
  expect(await screen.findByRole('button', { name: 'Retry delivery' })).toBeEnabled();
  fireEvent.click(refresh);
  expect(await screen.findByText('Showing earlier details')).toBeVisible();
  expect(screen.getByRole('dialog')).toHaveTextContent('m1');
  expect(screen.queryByRole('button', { name: 'Retry delivery' })).toBeNull();
  await userEvent.click(screen.getByRole('button', { name: 'Refresh history' }));
  expect(await screen.findByText(/No error details.*delivery ID and queued time/)).toBeVisible();
  fireEvent.click(refresh);
  expect(await screen.findByText('Delivery changed from failed to sent.')).toBeVisible();
  expect(mockApi.settings.retryMail).not.toHaveBeenCalled();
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
  await user.click(screen.getByRole('button', { name: 'Insert field into body' }));
  await user.click(await screen.findByRole('menuitem', { name: '{{duration_minutes}}' }));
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

it('moves focus from the sidebar to the destination heading', async () => {
  renderManagementWeb(<AppRoutes />, { auth: makeAuth(), initialEntries: ['/users'] });
  await userEvent.click(await screen.findByRole('link', { name: 'Access requests' }));
  expect(await screen.findByRole('heading', { level: 1, name: 'Access requests' })).toHaveFocus();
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
  await user.click(screen.getByRole('button', { name: decision === 'approve' ? /^Review approval/ : /^Deny/ }));
  expect(await screen.findByText('No pending requests.')).toBeInTheDocument();
  expect(mockApi.users.reviewAccessRequest).toHaveBeenCalledWith('request', decision,
    { email: 'user@example.test', roleId: 'ops', role: 'Operations', durationMinutes: 45, justification: 'Incident 421' });
});

it.each([true, false])('restores focus on return from a requester profile (still pending: %s)', async (pending) => {
  const user = userEvent.setup();
  const requester = { id: 'u1', displayName: 'Ada', email: 'ada@example.org', profile: {}, status: 'Active' };
  const request = { id: 'r1', userId: 'u1', roleId: 'ops', role: 'Operations', email: requester.email, durationMinutes: 45 };
  mockApi.users.getAccessRequests.mockResolvedValue([request]);
  mockApi.users.getUser.mockResolvedValue(requester);
  mockApi.users.getOnboarding.mockResolvedValue({ state: 'Active' });
  mockApi.users.getUserUpstreamIdentities.mockResolvedValue([]);
  mockApi.roles.getRole.mockResolvedValue({ permissions: ['groups:read'] });
  mockApi.roles.getPlatformPermissionCatalog.mockResolvedValue({ items: [] });
  const auth = makeAuth({ permissions: ['users:read', 'roles:read', 'roles:assign'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/access-requests'] });
  await user.click(await screen.findByRole('button', { name: /^Inspect role permissions/ }));
  expect(await screen.findByText('groups:read')).toBeVisible();
  await user.click(screen.getByRole('link', { name: requester.email }));
  const back = await screen.findByRole('link', { name: 'Back to access requests' });
  if (!pending) mockApi.users.getAccessRequests.mockResolvedValue([]);
  await user.click(back);
  if (pending) {
    expect(await screen.findByText('groups:read')).toBeVisible();
    await waitFor(() => expect(screen.getByRole('link', { name: requester.email })).toHaveFocus());
  } else {
    expect(await screen.findByText('No pending requests.')).toBeVisible();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Refresh' })).toHaveFocus());
  }
  expect(mockApi.users.reviewAccessRequest).not.toHaveBeenCalled();
});

it('requires all review permissions before loading private requests', async () => {
  const auth = makeAuth({ permissions: ['roles:read', 'roles:assign'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/access-requests'] });
  expect(await screen.findByRole('heading', { name: 'Access denied', level: 1 })).toHaveFocus();
  expect(screen.getByText(/Ask an administrator for/)).toHaveTextContent(/users:read$/);
  expect(screen.getByText(/Ask an administrator for/)).not.toHaveTextContent('roles:read');
  expect(screen.queryByRole('link', { name: 'Access requests' })).not.toBeInTheDocument();
  expect(mockApi.users.getAccessRequests).not.toHaveBeenCalled();
});

const observed = '2030-01-02T00:00:00Z';
const finding = {
  id: 'occurrence', category: 'credentials', target: 'application/credential', threshold: '7d',
  severity: 'critical', firstSeen: observed, lastSeen: observed, resolvedAt: null, acknowledgedAt: null,
};
const history = {
  observations: [{ category: 'credentials', lastSuccess: observed, unknown: false }], findings: [finding],
  deliveries: [{ findingId: 'occurrence', status: 'failed', failures: 3, notice: '7d' }],
};

it('keeps acknowledgement, notification settings and restricted data away from metrics readers', async () => {
  mockApi.settings.getHealthAlerts.mockResolvedValue(history);
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions: ['system:metrics'] }), initialEntries: ['/identity-health'] });
  await screen.findByText('No findings match these filters.');
  expect(screen.queryByText(/application\/credential|Notification preferences|Delivery 7d/)).not.toBeInTheDocument();
  expect(mockApi.settings.getHealthNotifications).not.toHaveBeenCalled();
});

it('acknowledges by keyboard, retains stale observations and shows resolved findings', async () => {
  const user = userEvent.setup();
  mockApi.settings.getHealthAlerts.mockResolvedValueOnce(history).mockResolvedValueOnce({
    ...history, findings: [{ ...finding, acknowledgedThreshold: '7d', acknowledgedAt: observed }],
  }).mockRejectedValueOnce(new Error('offline')).mockResolvedValue({
    ...history, findings: [{ ...finding, resolvedAt: observed }],
  });
  mockApi.settings.acknowledgeHealthAlert.mockResolvedValue(undefined);
  renderManagementWeb(<AppRoutes />, { auth: makeAuth(), initialEntries: ['/identity-health'] });
  const ack = await screen.findByRole('button', { name: 'Acknowledge application/credential' });
  expect(screen.getByText(/Delivery 7d · failed/)).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Open application credential' })).toHaveAttribute('href', '/applications/application?tab=credentials&credentialId=credential');
  ack.focus();
  await user.keyboard('{Enter}');
  await screen.findByText('Acknowledged · critical');
  expect(mockApi.settings.acknowledgeHealthAlert).toHaveBeenCalledWith('occurrence', '7d');
  const time = screen.getByText(/Last successful observation/).textContent;
  await user.click(screen.getByRole('button', { name: 'Refresh' }));
  await screen.findByText(/Alert refresh failed/);
  expect(screen.getByText(/Last successful observation/).textContent).toBe(time);
  await user.click(screen.getByRole('button', { name: 'Refresh' }));
  await user.selectOptions(screen.getByLabelText('Finding status'), 'Resolved');
  await screen.findByText('Resolved · critical');
  expect(screen.queryByRole('button', { name: /Acknowledge application/ })).not.toBeInTheDocument();
});

it('shows aggregate health to metrics readers and limits remediation links', async () => {
  const user = userEvent.setup();
  mockApi.settings.getIdentityHealth.mockResolvedValue({
    checkedAt: new Date().toISOString(), temporaryRoles: 2,
    checks: [{ id: 'credentials', title: 'Application credentials', status: 'warning', detail: 'One expires soon.' }],
  });
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions: ['system:metrics'] }), initialEntries: ['/identity-health'] });
  expect(await screen.findByText('One expires soon.')).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Browse all applications' })).not.toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Refresh' }));
  expect(mockApi.settings.getIdentityHealth).toHaveBeenCalledTimes(2);
});

it.each([true, false])('only links to affected health records with the relevant read permissions (%s)', async (allowed) => {
  const expiresAt = '2030-01-02T00:00:00Z';
  mockApi.settings.getIdentityHealth.mockResolvedValue({
    checkedAt: '2030-01-01T00:00:00Z', temporaryRoles: 1,
    checks: [{ id: 'credentials', title: 'Application credentials', status: 'warning', detail: 'One expires soon.' }],
    credentialAlerts: [{ applicationId: 'app1', clientId: 'inventory', credentialId: 'credential1', expiresAt }],
    temporaryGrants: [{ userId: 'u1', roleId: 'r1', role: 'Reviewer', email: 'alex@example.org', expiresAt }],
  });
  const permissions = ['system:metrics', 'users:read', ...(allowed ? ['roles:read', 'applications:read'] : [])];
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions }), initialEntries: ['/identity-health'] });
  await screen.findByText('One expires soon.');
  if (allowed) {
    await userEvent.click(screen.getByText('Credential alerts (1)'));
    await userEvent.click(screen.getByText('Temporary grants (1)'));
    expect(screen.getByRole('link', { name: /inventory/ })).toHaveAttribute('href', '/applications/app1?tab=credentials&credentialId=credential1');
    expect(screen.getByRole('link', { name: /alex@example.org/ })).toHaveAttribute('href', '/users/u1?tab=roles&roleId=r1&expectedExpiry=2030-01-02T00%3A00%3A00Z');
  } else {
    expect(screen.queryByText(/inventory|alex@example.org/)).not.toBeInTheDocument();
  }
});

it('opens a filtered credential list across pages and can return to the combined report', async () => {
  const user = userEvent.setup();
  mockApi.settings.getIdentityHealth.mockImplementation(async (page, _grantPage, status) => ({
    checkedAt: '2030-01-01T00:00:00Z', temporaryRoles: 0, credentialCount: 22,
    expiredCredentialCount: 1, expiringCredentialCount: 21,
    checks: [{ id: 'credentials', title: 'Application credentials', status: 'warning', detail: 'Rotate credentials.' }],
    credentialAlerts: [{ applicationId: 'app1', clientId: `${status ?? 'all'}-client-${page}`, credentialId: 'key1',
      expiresAt: status === 'expiring' ? '2030-01-02T00:00:00Z' : '2029-12-30T00:00:00Z' }],
  }));
  renderManagementWeb(<AppRoutes />, { auth: makeAuth(), initialEntries: ['/identity-health'] });
  await user.click(await screen.findByRole('button', { name: '21 expiring within 30 days' }));
  expect(await screen.findByRole('link', { name: /expiring-client-1.*Expires/ })).toBeVisible();
  await user.click(screen.getAllByRole('button', { name: 'Next expiring credentials' })[0]);
  expect(await screen.findByRole('link', { name: /expiring-client-2/ })).toBeVisible();
  await user.click(screen.getByRole('button', { name: '1 expired' }));
  expect(await screen.findByRole('link', { name: /expired-client-1.*Expired/ })).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'All credential alerts (22)' }));
  expect(await screen.findByRole('link', { name: /all-client-1/ })).toBeVisible();
});

it('pages health credentials and grants independently and adapts to a smaller report', async () => {
  const user = userEvent.setup();
  const expiresAt = '2030-01-02T00:00:00Z';
  let count = 21;
  mockApi.settings.getIdentityHealth.mockImplementation(async (credentialPage, grantPage) => ({
    checkedAt: '2030-01-01T00:00:00Z', temporaryRoles: count, credentialCount: count,
    checks: [{ id: 'credentials', title: 'Application credentials', status: 'warning', detail: 'Expiring soon.' }],
    credentialAlerts: [{ applicationId: 'app1', clientId: `client-${credentialPage}`, credentialId: 'credential1', expiresAt }],
    temporaryGrants: [{ userId: 'u1', roleId: 'r1', role: 'Reviewer', email: `user-${grantPage}@example.org`, expiresAt }],
  }));
  const permissions = ['system:metrics', 'users:read', 'roles:read', 'applications:read'];
  renderManagementWeb(<AppRoutes />, { auth: makeAuth({ permissions }), initialEntries: ['/identity-health'] });
  const credentials = await screen.findByText('Credential alerts (21)');
  expect(credentials.closest('details')).not.toHaveAttribute('open');
  await user.click(credentials);
  await user.click(screen.getByText('Temporary grants (21)'));
  const next = screen.getAllByRole('button', { name: 'Next credential alerts' });
  expect(next).toHaveLength(2);
  await user.click(next[1]);
  await screen.findByText(/client-2/);
  expect(credentials).toHaveFocus();
  expect(screen.getByText('user-1@example.org')).toBeInTheDocument();
  expect(screen.getByText('21–21 of 21')).toBeInTheDocument();
  await user.click(screen.getAllByRole('button', { name: 'Next temporary grants' })[0]);
  await screen.findByText('user-2@example.org');
  expect(screen.getAllByRole('button', { name: 'Next temporary grants' })[0]).toBeDisabled();
  await user.click(screen.getAllByRole('button', { name: 'Previous credential alerts' })[0]);
  await screen.findByText(/client-1/);
  expect(mockApi.settings.getIdentityHealth).toHaveBeenLastCalledWith(1, 2, undefined);
  count = 1;
  await user.click(screen.getByRole('button', { name: 'Refresh' }));
  await waitFor(() => expect(screen.queryAllByRole('button', { name: 'Next temporary grants' })).toHaveLength(0));
});

it.each([true, false])('opens the exact credential and returns to the same health alert (still listed: %s)', async (listed) => {
  const user = userEvent.setup();
  const expiresAt = '2030-01-02T00:00:00Z';
  const credentialId = 'alert-12345678';
  mockApi.settings.getIdentityHealth.mockImplementation(async credentialPage => ({
    checkedAt: '2030-01-01T00:00:00Z', temporaryRoles: 0, credentialCount: 21, checks: [],
    credentialAlerts: [{ applicationId: 'app1', clientId: `client-${credentialPage}`, credentialId, expiresAt }],
  }));
  mockApi.applications.getApplication.mockResolvedValue({
    id: 'app1', clientId: 'client-2', displayName: 'Inventory', profile: 'Web', clientType: 'Confidential',
    status: 'Active', allowedGrantTypes: ['authorization_code'], allowedScopes: [], redirectUris: [], postLogoutRedirectUris: [],
  });
  const credential = { type: 'ClientSecret', createdAt: '2021-01-01', expiresAt };
  mockApi.applications.listApplicationCredentials.mockResolvedValue([
    { ...credential, id: 'other-12345678', description: 'Other key' },
    ...(listed ? [{ ...credential, id: credentialId, description: 'Selected key' }] : []),
  ]);
  const auth = makeAuth({ permissions: ['system:metrics', 'applications:read'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/identity-health'] });
  await user.click(await screen.findByText('Credential alerts (21)'));
  await user.click(screen.getAllByRole('button', { name: 'Next credential alerts' })[0]);
  await user.click(await screen.findByRole('link', { name: /client-2/ }));
  if (listed) {
    const target = await screen.findByRole('row', { name: /Selected key/ });
    expect(target).toHaveFocus();
    expect(target).toHaveAttribute('aria-current', 'true');
    expect(target).toHaveTextContent('Health alert');
  } else {
    expect(await screen.findByText('Credential no longer listed')).toBeVisible();
    expect(screen.queryByText('Health alert')).toBeNull();
  }
  expect(screen.queryByRole('button', { name: /Revoke/ })).toBeNull();
  await user.click(screen.getByRole('link', { name: 'Back to health report' }));
  await waitFor(() => expect(screen.getByRole('link', { name: /client-2/ })).toHaveFocus());
  expect(screen.getByText('21–21 of 21')).toBeVisible();
});

it('returns from a temporary grant to its health link', async () => {
  const user = userEvent.setup();
  const email = 'alex@example.org';
  mockApi.settings.getIdentityHealth.mockResolvedValue({
    checkedAt: '2030-01-01T00:00:00Z', temporaryRoles: 1, checks: [],
    temporaryGrants: [{ userId: 'u1', roleId: 'r1', role: 'Reviewer', email, expiresAt: '2030-01-02T00:00:00Z' }],
  });
  mockApi.users.getUser.mockResolvedValue({ id: 'u1', displayName: 'Alex', email, profile: {}, status: 'Active' });
  mockApi.users.getOnboarding.mockResolvedValue({ state: 'Active' });
  mockApi.users.getUserUpstreamIdentities.mockResolvedValue([]);
  const auth = makeAuth({ permissions: ['system:metrics', 'users:read', 'roles:read'] });
  renderManagementWeb(<AppRoutes />, { auth, initialEntries: ['/identity-health'] });
  await user.click(await screen.findByText('Temporary grants (1)'));
  await user.click(screen.getByRole('link', { name: /alex@example\.org.*Reviewer/ }));
  await user.click(await screen.findByRole('link', { name: 'Back to health report' }));
  await waitFor(() => expect(screen.getByRole('link', { name: /alex@example\.org.*Reviewer/ })).toHaveFocus());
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
