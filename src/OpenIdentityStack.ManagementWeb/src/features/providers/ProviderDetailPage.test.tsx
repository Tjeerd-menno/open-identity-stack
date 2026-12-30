import { screen } from '@testing-library/react';
import { useQueryClient } from '@tanstack/react-query';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { Route, Routes } from 'react-router';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { ProviderDetailPage } from './ProviderDetailPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithStringError);

it('keeps only local edits when a concurrent provider change is accepted', async () => {
  resetApiMocks();
  const saved = { id: 'p1', displayName: 'North', clientId: 'original', scopes: ['openid'], status: 'Active' };
  mockApi.providers.getProvider.mockResolvedValue(saved);
  function UpdateRecord() {
    const cache = useQueryClient();
    return <button onClick={() => cache.setQueryData(['provider', 'p1'], {
      ...saved, clientId: 'updated', displayName: 'Regional',
    })}>Update record</button>;
  }
  renderManagementWeb(<Routes>
    <Route path="/providers/:providerId" element={<><UpdateRecord /><ProviderDetailPage /></>} />
  </Routes>, { auth: makeAuth({ permissions: ['providers:read', 'providers:write'] }), initialEntries: ['/providers/p1'] });
  const user = userEvent.setup();
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  await user.type(screen.getByLabelText('Display name'), ' office');
  await user.type(screen.getByLabelText('Client secret'), 'draft only');
  await user.click(screen.getByRole('button', { name: 'Update record' }));
  const warning = await screen.findByRole('alert');
  expect(warning).toHaveTextContent('Regional');
  expect(warning).not.toHaveTextContent('draft only');
  expect(screen.getByRole('button', { name: 'Save changes' })).toBeDisabled();
  await user.click(screen.getByRole('button', { name: 'Keep my edits' }));
  expect(screen.getByLabelText('Display name')).toHaveValue('North office');
  expect(screen.getByLabelText('Client secret')).toHaveValue('draft only');
  expect(screen.getByLabelText('Client ID')).toHaveValue('updated');
  expect(screen.getByRole('button', { name: 'Save changes' })).toBeEnabled();
  expect(mockApi.providers.updateProvider).not.toHaveBeenCalled();
});

it('protects provider drafts from another tab and clears the guard on save', async () => {
  resetApiMocks();
  const provider = { id: 'p1', name: 'provider', displayName: 'Provider', clientId: 'client', scopes: ['openid'], status: 'Active' };
  mockApi.providers.getProvider.mockResolvedValue(provider);
  mockApi.providers.updateProvider.mockImplementation(async () => {
    mockApi.providers.getProvider.mockResolvedValue({ ...provider, displayName: 'Provider 2' });
  });
  renderManagementWeb(<Routes>
    <Route path="/providers/:providerId" element={<ProviderDetailPage />} />
    <Route path="/providers" element={<p>Provider list</p>} />
  </Routes>, { auth: makeAuth({ permissions: ['providers:read', 'providers:write'] }), initialEntries: ['/providers/p1'] });
  const user = userEvent.setup();
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  await user.type(screen.getByLabelText('Display name'), ' 2');
  await user.click(screen.getByRole('tab', { name: 'Connection' }));
  await user.click(screen.getByRole('link', { name: 'Back to identity providers' }));
  // Mantine renders portals inline in tests, inside the inactive Settings tab.
  expect(await screen.findByRole('dialog', { hidden: true })).toHaveTextContent('Discard unsaved provider changes?');
  await user.click(screen.getByText('Cancel'));
  await user.click(screen.getByRole('tab', { name: 'Settings' }));
  expect(screen.getByLabelText('Display name')).toHaveValue('Provider 2');
  await user.click(screen.getByRole('button', { name: 'Save changes' }));
  await screen.findByRole('heading', { name: 'Provider 2' });
  await user.click(screen.getByRole('link', { name: 'Back to identity providers' }));
  expect(await screen.findByText('Provider list')).toBeVisible();
});

it('explains issuer replacement without offering an authority edit', async () => {
  resetApiMocks();
  mockApi.users.getIdentityMigrationInventory.mockResolvedValue({ items: [], totalCount: 0, page: 1, pageSize: 20 });
  mockApi.providers.getProvider.mockResolvedValue({ id: 'p1', name: 'provider', displayName: 'Provider', authority: 'https://discovery.example', clientId: 'client', scopes: ['openid'], jitProvisioningEnabled: true, status: 'Active', createdAt: '2026-09-05T00:00:00Z' });
  renderManagementWeb(<Routes><Route path="/providers/:providerId" element={<ProviderDetailPage />} /></Routes>, { auth: makeAuth(), initialEntries: ['/providers/p1'] });
  expect(await screen.findByText(/Register a new provider and explicitly migrate identities/)).toBeInTheDocument();
  expect(screen.getByText('Discovery authority')).toBeInTheDocument();
  expect(screen.queryByRole('textbox', { name: /authority/i })).not.toBeInTheDocument();
  expect(screen.getByLabelText('Account connection link')).toHaveValue('http://localhost:5000/Account/Connections?provider=provider');
  expect(screen.getByRole('button', { name: 'Copy connection link' })).toBeVisible();
});


it('does not request user identity inventory without users read permission', async () => {
  resetApiMocks();
  mockApi.providers.getProvider.mockResolvedValue({ id: 'p1', name: 'provider', displayName: 'Provider', authority: 'https://discovery.example', clientId: 'client', scopes: ['openid'], jitProvisioningEnabled: true, status: 'Active', createdAt: '2026-09-05T00:00:00Z' });
  renderManagementWeb(<Routes><Route path="/providers/:providerId" element={<ProviderDetailPage />} /></Routes>, { auth: makeAuth({ permissions: ['providers:read'] }), initialEntries: ['/providers/p1'] });
  expect(await screen.findByText('Discovery authority')).toBeInTheDocument();
  expect(screen.queryByText('Identity migration inventory')).not.toBeInTheDocument();
  expect(mockApi.users.getIdentityMigrationInventory).not.toHaveBeenCalled();
});

it('does not offer a connection link for a disabled provider', async () => {
  resetApiMocks();
  mockApi.providers.getProvider.mockResolvedValue({ id: 'p1', name: 'provider', scopes: [], status: 'Disabled' });
  renderManagementWeb(<ProviderDetailPage />, { auth: makeAuth({ permissions: ['providers:read'] }) });
  await screen.findByText('Discovery authority');
  expect(screen.queryByLabelText('Account connection link')).not.toBeInTheDocument();
});
