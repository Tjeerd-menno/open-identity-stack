import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { beforeEach, expect, it, vi } from 'vitest';
import { renderManagementWeb } from '@/test/render';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { ResourceAccessPanel } from './ResourceAccessPanel';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithStringError);

beforeEach(() => {
  resetApiMocks();
  mockApi.applications.listProtectedResources.mockResolvedValue([
    { id: 'resource', displayName: 'Orders API', audience: 'https://orders.example.com', scope: 'orders', permissionNamespaces: ['orders'], enabled: true, revision: 2, isAdministrative: false },
    { id: 'admin', displayName: 'Admin API', audience: 'urn:openidentitystack:admin-api', scope: 'ois.admin', permissionNamespaces: ['openidentitystack'], enabled: true, revision: 1, isAdministrative: true },
  ]);
  mockApi.applications.listClientResourceGrants.mockResolvedValue([
    { resourceId: 'resource', delegatedPermissions: ['orders:invoice:read'], applicationPermissions: [], revision: 3 },
  ]);
});

it('retains the resource draft until discard is confirmed', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ResourceAccessPanel applicationId="client" clientId="orders-web" canWrite />);
  await user.click(await screen.findByRole('button', { name: 'Add protected resource' }));
  const field = screen.getByLabelText(/Permission namespaces/);
  await user.type(field, 'orders{Enter}billing');
  await user.keyboard('{Escape}');
  expect(await screen.findByRole('dialog', { name: 'Discard protected resource draft?' })).toBeVisible();
  await user.keyboard('{Escape}');
  expect(field).toHaveValue('orders\nbilling');
  await user.keyboard('{Escape}');
  await user.click(await screen.findByRole('button', { name: 'Discard draft' }));
  expect(screen.queryByRole('dialog', { name: 'Add protected resource' })).toBeNull();
});

it('preserves the audience, scope and revision when editing a resource mapping', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ResourceAccessPanel applicationId="client" clientId="orders-web" canWrite />);
  const selector = screen.getByRole('combobox', { name: 'Protected resource' });
  await waitFor(() => expect(selector).toBeEnabled());
  await user.click(selector);
  await user.keyboard('{ArrowDown}{Enter}');
  await user.click(screen.getByRole('button', { name: 'Edit resource mapping' }));
  expect(screen.getByLabelText(/Audience URI/)).toHaveAttribute('readonly');
  expect(screen.getByLabelText(/Resource scope/)).toHaveAttribute('readonly');
  await user.type(screen.getByLabelText(/Permission namespaces/), '{Enter}billing,orders');
  await user.click(screen.getByRole('checkbox', { name: 'Enabled' }));
  await user.click(screen.getByRole('button', { name: 'Save resource' }));
  await waitFor(() => expect(mockApi.applications.configureProtectedResource).toHaveBeenCalledWith('resource', {
    displayName: 'Orders API', audience: 'https://orders.example.com', scope: 'orders',
    permissionNamespaces: ['orders', 'billing'], enabled: false, expectedRevision: 2,
  }));
});

it('saves delegated and machine permissions separately with the observed revision', async () => {
  const user = userEvent.setup();
  mockApi.applications.configureClientResourceGrant.mockResolvedValue({
    revision: 4, delegatedPermissions: ['orders:invoice:read'], applicationPermissions: ['orders:invoice:write'],
  });
  renderManagementWeb(<ResourceAccessPanel applicationId="client" clientId="orders-web" canWrite />);
  await waitFor(() => expect(screen.getByRole('combobox', { name: 'Protected resource' })).toBeEnabled());
  await user.click(screen.getByRole('combobox', { name: 'Protected resource' }));
  await user.keyboard('{ArrowDown}{Enter}');
  await user.type(screen.getByLabelText('Application permissions'), 'orders:invoice:write');
  await user.click(screen.getByRole('button', { name: 'Save resource grant' }));
  await waitFor(() => expect(mockApi.applications.configureClientResourceGrant).toHaveBeenCalledWith('client', 'resource', {
    delegatedPermissions: ['orders:invoice:read'], applicationPermissions: ['orders:invoice:write'], expectedRevision: 3,
  }));
  expect(await screen.findByText('Resource grant saved.')).toBeVisible();
  await user.clear(screen.getByLabelText('Application permissions'));
  expect(screen.queryByText('Resource grant saved.')).toBeNull();
  expect(screen.getByText('Unsaved changes')).toBeVisible();
});

it('preserves a dirty grant until the operator explicitly discards it', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ResourceAccessPanel applicationId="client" clientId="orders-web" canWrite />);
  const selector = screen.getByRole('combobox', { name: 'Protected resource' });
  await waitFor(() => expect(selector).toBeEnabled());
  await user.click(selector);
  await user.keyboard('{ArrowDown}{Enter}');
  await user.clear(screen.getByLabelText('Delegated permission ceiling'));
  await user.click(selector);
  await user.click(screen.getByRole('option', { name: /Admin API/ }));
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(screen.getByLabelText('Delegated permission ceiling')).toHaveValue('');
  await user.click(selector);
  await user.click(screen.getByRole('option', { name: /Admin API/ }));
  await user.click(screen.getByRole('button', { name: 'Discard changes' }));
  expect(screen.getByText('Administrative access requires its dedicated approval workflow.')).toBeVisible();
  expect(mockApi.applications.configureClientResourceGrant).not.toHaveBeenCalled();
});

it('prevents switching resources while a grant save is pending', async () => {
  const user = userEvent.setup();
  let completeSave!: (value: { revision: number }) => void;
  mockApi.applications.configureClientResourceGrant.mockReturnValue(new Promise((resolve) => { completeSave = resolve; }));
  renderManagementWeb(<ResourceAccessPanel applicationId="client" clientId="orders-web" canWrite />);
  const selector = screen.getByRole('combobox', { name: 'Protected resource' });
  await waitFor(() => expect(selector).toBeEnabled());
  await user.click(selector);
  await user.keyboard('{ArrowDown}{Enter}');

  await user.click(screen.getByRole('button', { name: 'Save resource grant' }));

  await waitFor(() => expect(selector).toBeDisabled());
  const saved = { revision: 4, delegatedPermissions: ['orders:invoice:read'], applicationPermissions: [] };
  completeSave(saved);
  await waitFor(() => expect(selector).toBeEnabled());
});

it('confirms and revokes an existing resource grant at its observed revision', async () => {
  const user = userEvent.setup();
  mockApi.applications.revokeClientResourceGrant.mockResolvedValue(undefined);
  renderManagementWeb(<ResourceAccessPanel applicationId="client" clientId="orders-web" canWrite />);
  const selector = screen.getByRole('combobox', { name: 'Protected resource' });
  await waitFor(() => expect(selector).toBeEnabled());
  await user.click(selector);
  await user.keyboard('{ArrowDown}{Enter}');

  await user.click(screen.getByRole('button', { name: 'Revoke resource grant' }));
  const review = screen.getByRole('dialog', { name: 'Revoke resource grant' });
  expect(review).toHaveTextContent('Orders API (https://orders.example.com)');
  expect(review).toHaveTextContent('client orders-web');
  await user.click(screen.getByRole('button', { name: 'Confirm revocation' }));

  await waitFor(() => expect(mockApi.applications.revokeClientResourceGrant).toHaveBeenCalledWith('client', 'resource', 3));
  await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Revoke resource grant' })).not.toBeInTheDocument());
  expect(screen.getByLabelText('Delegated permission ceiling')).toHaveValue('');
});

it('disambiguates resources with the same display name by audience and scope', async () => {
  const user = userEvent.setup();
  mockApi.applications.listProtectedResources.mockResolvedValue([
    { id: 'orders-read', displayName: 'Orders API', audience: 'https://orders.example.com', scope: 'orders.read', permissionNamespaces: ['orders'], enabled: true, revision: 1, isAdministrative: false },
    { id: 'orders-write', displayName: 'Orders API', audience: 'https://fulfillment.example.com', scope: 'orders.write', permissionNamespaces: ['orders'], enabled: true, revision: 1, isAdministrative: false },
  ]);
  renderManagementWeb(<ResourceAccessPanel applicationId="client" clientId="orders-web" canWrite />);
  const selector = screen.getByRole('combobox', { name: 'Protected resource' });
  await waitFor(() => expect(selector).toBeEnabled());

  await user.click(selector);

  expect(screen.getByRole('option', { name: 'Orders API — https://orders.example.com — orders.read' })).toBeInTheDocument();
  expect(screen.getByRole('option', { name: 'Orders API — https://fulfillment.example.com — orders.write' })).toBeInTheDocument();
});

it('clears grant editing state while grants for a different application load', async () => {
  const user = userEvent.setup();
  let completeSecondLoad!: (value: Array<{ resourceId: string; delegatedPermissions: string[]; applicationPermissions: string[]; revision: number }>) => void;
  mockApi.applications.listClientResourceGrants.mockImplementation((applicationId) => applicationId === 'client-one'
    ? Promise.resolve([{ resourceId: 'resource', delegatedPermissions: ['orders:first:read'], applicationPermissions: [], revision: 3 }])
    : new Promise((resolve) => { completeSecondLoad = resolve; }));
  function SwitchingPanel() {
    const [applicationId, setApplicationId] = useState('client-one');
    return <>
      <button onClick={() => setApplicationId('client-two')}>Switch application</button>
      <ResourceAccessPanel applicationId={applicationId} clientId={applicationId} canWrite />
    </>;
  }
  renderManagementWeb(<SwitchingPanel />);
  const selector = screen.getByRole('combobox', { name: 'Protected resource' });
  await waitFor(() => expect(selector).toBeEnabled());
  await user.click(selector);
  await user.keyboard('{ArrowDown}{Enter}');
  expect(screen.getByLabelText('Delegated permission ceiling')).toHaveValue('orders:first:read');
  await user.click(screen.getByRole('button', { name: 'Add protected resource' }));
  expect(screen.getByRole('dialog', { name: 'Add protected resource' })).toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Switch application' }));

  const switchedSelector = screen.getByRole('combobox', { name: 'Protected resource' });
  expect(switchedSelector).toHaveValue('');
  expect(screen.queryByRole('dialog', { name: 'Add protected resource' })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Save resource grant' })).not.toBeInTheDocument();
  completeSecondLoad([{ resourceId: 'resource', delegatedPermissions: ['orders:second:read'], applicationPermissions: [], revision: 9 }]);
  await waitFor(() => expect(switchedSelector).toBeEnabled());
  await user.click(switchedSelector);
  await user.keyboard('{ArrowDown}{Enter}');
  expect(screen.getByLabelText('Delegated permission ceiling')).toHaveValue('orders:second:read');
});

it('requires the dedicated administrative workflow even for application writers', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ResourceAccessPanel applicationId="client" clientId="orders-web" canWrite />);
  await waitFor(() => expect(screen.getByRole('combobox', { name: 'Protected resource' })).toBeEnabled());
  await user.click(screen.getByRole('combobox', { name: 'Protected resource' }));
  await user.keyboard('{ArrowDown}{ArrowDown}{Enter}');
  expect(screen.getByText('Administrative access requires its dedicated approval workflow.')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Save resource grant' })).not.toBeInTheDocument();
});

it('hides mutation controls for read-only operators', async () => {
  renderManagementWeb(<ResourceAccessPanel applicationId="client" clientId="orders-web" canWrite={false} />);
  await waitFor(() => expect(screen.getByRole('combobox', { name: 'Protected resource' })).toBeEnabled());
  expect(screen.queryByRole('button', { name: 'Add protected resource' })).not.toBeInTheDocument();
});
