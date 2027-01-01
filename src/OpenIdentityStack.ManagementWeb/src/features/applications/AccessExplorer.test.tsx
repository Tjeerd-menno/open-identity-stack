import { fireEvent, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { Route, Routes } from 'react-router';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { AccessExplorer } from './AccessExplorer';
import { WhatIfPanel } from './WhatIfPanel';
import { ApplicationDetailPage } from './ApplicationDetailPage';

vi.mock('@/lib/api', async () => {
  const { apiWithStringError } = await import('@/test/mock-api');
  return {
    ...apiWithStringError,
    api: {
      ...apiWithStringError.api,
      administrativeAccess: { get: async () => ({ approved: false, delegatedPermissions: [], applicationPermissions: [], revision: null }) },
    },
  };
});

beforeEach(() => {
  resetApiMocks();
  mockApi.applications.getApplication.mockResolvedValue({
    id: 'app', clientId: 'web', displayName: 'Orders', profile: 'Web', clientType: 'Confidential',
    status: 'Active', allowedGrantTypes: ['authorization_code'], allowedScopes: ['orders'], createdAt: '2026-06-01T00:00:00Z',
    redirectUris: ['https://orders.example.org/'], postLogoutRedirectUris: [],
  });
  mockApi.applications.listApplicationCredentials.mockResolvedValue([]);
  mockApi.roles.getPlatformPermissionCatalog.mockResolvedValue({
    items: [{ permission: 'users:read', assignable: true }, { permission: 'users:*', assignable: true }],
  });
});

it.each(['secret', 'certificate'])('protects the %s draft until explicit discard', async kind => {
  const user = userEvent.setup();
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth(), initialEntries: ['/?tab=credentials'] });
  await user.click(await screen.findByRole('button', { name: `Add ${kind}` }));
  const description = await screen.findByRole('textbox', { name: 'Description' });
  await user.type(description, 'Production');
  await user.keyboard('{Escape}');
  expect(await screen.findByRole('dialog', { name: /Discard .* draft/ })).toBeVisible();
  await user.keyboard('{Escape}');
  expect(description).toHaveValue('Production');
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  await user.click(await screen.findByRole('button', { name: 'Discard draft' }));
  expect(description).not.toBeInTheDocument();
});

it('guards the pending operation and only releases the one-time result after storage is confirmed', async () => {
  const user = userEvent.setup();
  let issue!: () => void;
  const value = crypto.randomUUID();
  mockApi.applications.addApplicationSecret.mockReturnValueOnce(new Promise(resolve => {
    issue = () => resolve({ clientSecret: value });
  }));
  renderManagementWeb(<Routes>
    <Route path="/applications/:applicationId" element={<ApplicationDetailPage />} />
    <Route path="/applications" element={<p>Directory</p>} />
  </Routes>, { auth: makeAuth(), initialEntries: ['/applications/app?tab=credentials'] });
  const back = await screen.findByRole('link', { name: 'Back to applications' });
  await user.click(await screen.findByRole('button', { name: 'Add secret' }));
  await user.click(await screen.findByRole('button', { name: 'Generate secret' }));
  await user.keyboard('{Escape}');
  expect(screen.getByRole('button', { name: 'Cancel' })).toBeDisabled();
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
  fireEvent.click(back);
  expect(screen.queryByText('Directory')).toBeNull();
  issue();
  const done = await screen.findByRole('button', { name: 'Done' });
  expect(screen.getByText(/Store the secret for/)).toHaveFocus();
  expect(done).toBeDisabled();
  await user.keyboard('{Escape}');
  fireEvent.mouseDown(document.body);
  fireEvent.click(back);
  expect(screen.getByText(value)).toBeVisible();
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
  await user.click(screen.getByRole('checkbox', { name: /stored this secret securely/ }));
  await user.click(done);
  expect(screen.queryByText(value)).toBeNull();
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
  await user.click(back);
  expect(await screen.findByText('Directory')).toBeVisible();
});

it.each(['listed', 'missing', 'restricted'])('resolves a %s credential reference in a fresh tab', async scenario => {
  const credential = { type: 'ClientSecret', createdAt: '2021-01-01' };
  mockApi.applications.listApplicationCredentials.mockResolvedValue([
    { ...credential, id: 'key1', description: 'First credential' },
    { ...credential, id: 'key2', description: 'Second credential' },
  ]);
  const permissions = scenario === 'restricted' ? ['applications:read'] : ['applications:read', 'system:metrics'];
  const id = scenario === 'missing' ? 'unknown-credential' : 'key2';
  renderManagementWeb(<Routes>
    <Route path="/applications/:applicationId" element={<ApplicationDetailPage />} />
  </Routes>, { auth: makeAuth({ permissions }), initialEntries: [`/applications/app?tab=credentials&credentialId=${id}`] });
  const row = await screen.findByRole('row', { name: /Second credential/ });
  expect(mockApi.applications.listApplicationCredentials).toHaveBeenCalledWith('app');
  if (scenario === 'listed') {
    expect(row).toHaveFocus();
    expect(row).toHaveTextContent('Health alert');
  } else {
    expect(screen.queryByText('Health alert')).toBeNull();
    if (scenario === 'missing') {
      expect(screen.getByText('Credential no longer listed')).toBeVisible();
      expect(screen.queryByText(/unknown-credential/)).toBeNull();
    } else {
      expect(screen.queryByText('Credential no longer listed')).toBeNull();
      expect(screen.queryByText('Back to health report')).toBeNull();
    }
  }
});

it('removes just the chosen OAuth scope by keyboard and returns to the input', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth() });
  await user.click(await screen.findByRole('button', { name: 'Edit OAuth configuration' }));
  const input = await screen.findByPlaceholderText('Add a scope');
  await user.type(input, 'profile{Enter}email{Enter}');
  await user.tab({ shift: true });
  await user.tab({ shift: true });
  expect(screen.getByRole('button', { name: 'Remove scope profile' })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(input).toHaveFocus();
  expect(screen.getByText('Removed scope profile.')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Save configuration' }));
  await waitFor(() => expect(mockApi.applications.configureApplicationOAuth).toHaveBeenCalledWith(
    'app', expect.objectContaining({ allowedScopes: ['orders', 'email'] }),
  ));
});

it('returns to an invalid redirect, clears the error after correction and guards dismissal', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth() });
  await user.click(await screen.findByRole('button', { name: 'Edit OAuth configuration' }));
  const uri = await screen.findByRole('textbox', { name: 'Redirect URI 1' });
  await user.clear(uri);
  await user.click(screen.getByRole('button', { name: 'Save configuration' }));
  await waitFor(() => expect(uri).toHaveFocus());
  expect(uri).toHaveAccessibleDescription(/At least one redirect URI/);
  await user.paste('https://orders.example.org/callback');
  expect(uri).not.toHaveAttribute('aria-invalid', 'true');
  await user.keyboard('{Escape}');
  expect(await screen.findByRole('dialog', { name: 'Discard OAuth configuration draft?' })).toBeVisible();
  await user.keyboard('{Escape}');
  expect(uri).toHaveValue('https://orders.example.org/callback');
  expect(mockApi.applications.configureApplicationOAuth).not.toHaveBeenCalled();
});

it('offers catalog permissions by ceiling and checks pasted values before approval', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth(), initialEntries: ['/?tab=administrative-access'] });
  await user.click(await screen.findByRole('combobox', { name: 'Add a machine permission' }, { timeout: 4000 }));
  await user.click(await screen.findByRole('option', { name: 'users:read' }));
  expect(screen.getByLabelText('Machine permission ceiling')).toHaveValue('users:read');
  const field = screen.getByLabelText('Delegated permission ceiling');
  await user.click(field);
  await user.paste('users:*, users:reed');
  expect(screen.getByText(/Check “users:reed”/)).toBeVisible();
  const save = screen.getByRole('button', { name: 'Request administrative approval' });
  expect(save).toBeDisabled();
  await user.clear(field);
  await user.paste('users:*, USERS:READ');
  expect(save).toBeEnabled();
});

it('does not request catalog suggestions without role read permission', async () => {
  renderManagementWeb(<ApplicationDetailPage />, {
    auth: makeAuth({ permissions: ['applications:read', 'applications:write'] }), initialEntries: ['/?tab=administrative-access'],
  });
  expect(await screen.findByLabelText('Machine permission ceiling')).toBeEnabled();
  expect(mockApi.roles.getPlatformPermissionCatalog).not.toHaveBeenCalled();
});

it('guards application settings, retains other drafts after saving, and confirms one exit', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<Routes>
    <Route path="/applications/:applicationId" element={<ApplicationDetailPage />} />
    <Route path="/applications" element={<p>Directory</p>} />
  </Routes>, { auth: makeAuth(), initialEntries: ['/applications/app?tab=settings'] });
  const section = await screen.findByLabelText('Application section');
  const back = screen.getByRole('link', { name: 'Back to applications' });
  await user.type(screen.getByLabelText('Display name'), ' draft');
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false);
  await user.click(back);
  expect(await screen.findByRole('dialog')).toHaveTextContent('Discard unsaved application settings changes?');
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  await user.selectOptions(section, 'administrative-access');
  await user.type(await screen.findByLabelText('Machine permission ceiling'), 'users:read');
  await user.click(back);
  expect(await screen.findByRole('dialog')).toHaveTextContent('application settings and Admin API grant');
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  await user.selectOptions(section, 'settings');
  expect(screen.getByLabelText('Display name')).toHaveValue('Orders draft');
  await user.click(screen.getByRole('button', { name: 'Save changes' }));
  await waitFor(() => expect(mockApi.applications.updateApplicationMetadata).toHaveBeenCalledOnce());
  await user.click(back);
  expect(await screen.findByRole('dialog')).toHaveTextContent('Discard unsaved Admin API grant changes?');
  await user.click(screen.getByRole('button', { name: 'Discard and leave' }));
  expect(await screen.findByText('Directory')).toBeVisible();
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true);
});

it('guards a resource grant even from another section', async () => {
  const user = userEvent.setup();
  mockApi.applications.listProtectedResources.mockResolvedValue([
    { id: 'api', displayName: 'Orders API', scope: 'orders', audience: 'urn:orders', permissionNamespaces: ['orders'], enabled: true },
  ]);
  mockApi.applications.listClientResourceGrants.mockResolvedValue([]);
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth(), initialEntries: ['/?tab=resources'] });
  const resource = await screen.findByRole('combobox', { name: 'Protected resource' }, { timeout: 4000 });
  await waitFor(() => expect(resource).toBeEnabled());
  await user.click(resource);
  await user.keyboard('{ArrowDown}{Enter}');
  await user.type(screen.getByLabelText('Application permissions'), 'orders:read');
  await user.selectOptions(screen.getByLabelText('Application section'), 'settings');
  await user.click(screen.getByRole('link', { name: 'Back to applications' }));
  expect(await screen.findByRole('dialog')).toHaveTextContent('Discard unsaved resource grant changes?');
});

it('preserves application edits across sections and requires confirmation before disabling the client', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth() });
  const section = await screen.findByLabelText('Application section');
  expect(screen.queryByRole('button', { name: 'Disable' })).toBeNull();
  await user.selectOptions(section, 'administrative-access');
  await user.type(await screen.findByLabelText('Machine permission ceiling'), 'users:read');
  await user.click(screen.getByRole('link', { name: 'Back to applications' }));
  expect(await screen.findByRole('dialog')).toHaveTextContent('Discard unsaved Admin API grant changes?');
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  await user.selectOptions(section, 'settings');
  await user.type(screen.getByLabelText('Display name'), ' draft');
  await user.selectOptions(section, 'administrative-access');
  expect(screen.getByLabelText('Machine permission ceiling')).toHaveValue('users:read');
  await user.selectOptions(section, 'settings');
  expect(screen.getByLabelText('Display name')).toHaveValue('Orders draft');
  await user.click(screen.getByRole('button', { name: 'Disable' }));
  expect(await screen.findByRole('dialog')).toHaveTextContent('Orders (web)');
  expect(mockApi.applications.disableApplication).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: 'Disable application' }));
  await waitFor(() => expect(mockApi.applications.disableApplication).toHaveBeenCalledWith('app'));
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

it('searches and selects a user beyond the first page in the same field', async () => {
  const user = userEvent.setup();
  mockApi.users.getUsers.mockImplementation(({ search }) => Promise.resolve(page(
    search === 'Morgan' ? [{ id: 'morgan', displayName: 'Morgan', email: 'morgan@example.com' }] : [],
  )));
  mockApi.applications.listProtectedResources.mockResolvedValue([{ id: 'api', displayName: 'Orders', scope: 'orders', audience: 'urn:orders' }]);
  mockApi.applications.explainDelegatedAccess.mockResolvedValue({ permissions: [], roleSources: [] });
  renderManagementWeb(<AccessExplorer applicationId="app" canWrite onOpenResources={vi.fn()} />);
  const field = await screen.findByRole('combobox', { name: 'User' });
  await user.type(field, 'Morgan');
  await user.click(await screen.findByRole('option', { name: /Morgan/ }));
  await user.click(screen.getByRole('combobox', { name: 'Protected resource' }));
  await user.click(await screen.findByRole('option', { name: /Orders/ }));
  expect(await screen.findByText('0 of 0 permissions included')).toBeVisible();
  expect(mockApi.users.getUsers).toHaveBeenLastCalledWith({ page: 1, pageSize: 25, search: 'Morgan' });
  await user.clear(field);
  expect(screen.queryByText('0 of 0 permissions included')).toBeNull();
});

it.each([true, false])('explains empty resources before asking for a user, write access %s', async canWrite => {
  mockApi.applications.listProtectedResources.mockResolvedValue([]);
  mockApi.applications.listClientResourceGrants.mockResolvedValue([]);
  const permissions = ['applications:read', 'users:read', 'groups:read', 'roles:read', 'application-permissions:read'];
  if (canWrite) permissions.push('applications:write');
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth({ permissions }), initialEntries: ['/?tab=explorer'] });
  const open = await screen.findByRole('button', { name: 'Open Resource access' }, { timeout: 5000 });
  expect(screen.queryByRole('combobox', { name: 'User' })).toBeNull();
  expect(mockApi.users.getUsers).not.toHaveBeenCalled();
  await userEvent.click(open);
  expect(await screen.findByText(/No protected resources yet/, {}, { timeout: 5000 })).toBeVisible();
  expect(screen.queryByRole('combobox', { name: 'Protected resource' })).toBeNull();
  const add = screen.queryByRole('button', { name: 'Add protected resource' });
  if (canWrite) expect(add).toBeVisible();
  else {
    expect(add).toBeNull();
    expect(screen.getByText(/Ask an application administrator/)).toBeVisible();
  }
});

it('keeps setup and access in one keyboard sequence', async () => {
  const user = userEvent.setup();
  mockApi.applications.listProtectedResources.mockResolvedValue([]);
  mockApi.applications.listClientResourceGrants.mockResolvedValue([]);
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth() });
  const setup = await screen.findByRole('group', { name: 'Client setup' });
  expect(setup).toHaveTextContent('Overview');
  expect(screen.getByRole('group', { name: 'Access' })).toHaveTextContent('Admin API permissions');
  await user.click(screen.getByRole('tab', { name: 'Settings' }));
  await user.keyboard('{ArrowRight}');
  expect(screen.getByRole('tab', { name: 'Resource access' })).toHaveFocus();
  expect(screen.getByLabelText('Application section')).toHaveValue('resources');
});

it.each(['users:read', 'roles:read', 'groups:read', 'application-permissions:read'])('blocks the effective access route without %s', async missing => {
  const permissions = ['applications:read', 'users:read', 'roles:read', 'groups:read', 'application-permissions:read'].filter(p => p !== missing);
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth({ permissions }), initialEntries: ['/?tab=effective'] });
  await screen.findByRole('tab', { name: 'Resource access' });
  expect(screen.getByLabelText('Application section')).toHaveValue('config');
  expect(screen.queryByRole('tab', { name: 'Effective access' })).toBeNull();
  expect(mockApi.applications.listEffectiveAccess).not.toHaveBeenCalled();
});

it('keeps the explorer and user lookup hidden with only application read access', async () => {
  renderManagementWeb(<ApplicationDetailPage />, {
    auth: makeAuth({ permissions: ['applications:read'] }), initialEntries: ['/?tab=explorer'],
  });
  expect(await screen.findByRole('tab', { name: 'Resource access' })).toBeVisible();
  expect(screen.getByRole('tab', { name: 'OAuth setup' })).toBeVisible();
  expect(screen.getByRole('tab', { name: 'Admin API permissions' })).toBeVisible();
  expect(screen.getByLabelText('Application section')).toHaveValue('config');
  expect(screen.getByLabelText('Application section')).not.toHaveTextContent('Inspect access');
  expect(screen.queryByRole('tab', { name: 'Inspect access' })).toBeNull();
  expect(mockApi.users.getUsers).not.toHaveBeenCalled();
});

it('restores the credentials tab and identifies expired and revoked credentials before revocation', async () => {
  const user = userEvent.setup();
  const expired = { type: 'ClientSecret', createdAt: '2021-01-01', expiresAt: '2022-01-01' };
  mockApi.applications.listApplicationCredentials.mockResolvedValue([
    { ...expired, id: 'id-12345678', description: 'Build agent' },
    { ...expired, id: 'id-87654321', revokedAt: '2021-02-01' },
  ]);
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth(), initialEntries: ['/applications/app?tab=credentials'] });
  expect(await screen.findByText('Expired')).toBeVisible();
  expect(screen.getByText('Revoked')).toBeVisible();
  await user.click(screen.getByRole('button', { name: /Revoke .*Build agent.*12345678/ }));
  expect(await screen.findByRole('dialog')).toHaveTextContent(/Build agent.*12345678 for web/);
});

it('makes revocation explicit when rotating secrets', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth(), initialEntries: ['/?tab=credentials'] });
  await user.click(await screen.findByRole('button', { name: 'Add secret' }));
  await user.click(await screen.findByRole('checkbox', { name: 'Revoke existing secrets' }));
  expect(screen.getByText(/previous secrets for web/)).toBeVisible();
  expect(screen.getByRole('button', { name: 'Generate and revoke existing secrets' })).toBeVisible();
});

it('shows a failed credentials read without a zero count and retries it', async () => {
  const user = userEvent.setup();
  mockApi.applications.listApplicationCredentials.mockRejectedValueOnce(new Error('Credentials unavailable'));
  renderManagementWeb(<ApplicationDetailPage />, { auth: makeAuth({ permissions: ['applications:read'] }) });
  await user.click(await screen.findByRole('tab', { name: /Credentials/ }));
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
  renderManagementWeb(<AccessExplorer applicationId="app" canWrite onOpenResources={vi.fn()} />);
  const choose = async (name: string, label: RegExp) => {
    const select = await screen.findByRole('combobox', { name });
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
