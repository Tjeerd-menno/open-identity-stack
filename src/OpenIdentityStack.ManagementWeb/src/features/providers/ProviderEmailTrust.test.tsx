import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { Route, Routes } from 'react-router';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { ProviderDetailPage } from './ProviderDetailPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithStringError);

beforeEach(() => {
  resetApiMocks();
  mockApi.providers.getProvider.mockResolvedValue({ id: 'p1', name: 'provider', displayName: 'Provider', authority: 'https://issuer.example', clientId: 'client', scopes: [], status: 'Active', createdAt: '2026-06-01T00:00:00Z', jitProvisioningEnabled: true, trustEmailVerification: false });
  mockApi.providers.setEmailVerificationTrust.mockResolvedValue(undefined);
});

it('retains the provider draft across tabs and reviews disabling the named issuer', async () => {
  const user = userEvent.setup();
  renderManagementWeb(<ProviderDetailPage />, { auth: makeAuth({ permissions: ['providers:read', 'providers:write'] }) });
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  await user.type(screen.getByLabelText('Display name'), ' draft');
  await user.click(screen.getByRole('tab', { name: 'Connection' }));
  await user.click(screen.getByRole('tab', { name: 'Settings' }));
  expect(screen.getByLabelText('Display name')).toHaveValue('Provider draft');
  await user.click(screen.getByRole('button', { name: 'Disable provider' }));
  expect(await screen.findByRole('dialog')).toHaveTextContent('Provider (https://issuer.example)');
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(mockApi.providers.disableProvider).not.toHaveBeenCalled();
});

it.each([true, false])('only provider writers can change email verification trust: %s', async (canWrite) => {
  const user = userEvent.setup();
  renderManagementWeb(<Routes><Route path="/providers/:providerId" element={<ProviderDetailPage />} /></Routes>, {
    auth: makeAuth({ permissions: canWrite ? ['providers:read', 'providers:write'] : ['providers:read'] }), initialEntries: ['/providers/p1'],
  });
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  const toggle = screen.getByRole('switch', { name: 'Trust email verification' });
  expect(toggle).not.toBeChecked();
  if (canWrite) {
    await user.click(toggle);
    await waitFor(() => expect(mockApi.providers.setEmailVerificationTrust).toHaveBeenCalledWith('p1', true));
  } else {
    expect(toggle).toBeDisabled();
  }
});

it('confirms withdrawal, explains revocation, and preserves the switch after failure', async () => {
  const user = userEvent.setup();
  mockApi.providers.getProvider.mockResolvedValue({ id: 'p1', name: 'provider', displayName: 'Provider', authority: 'https://issuer.example', clientId: 'client', scopes: [], status: 'Active', createdAt: '2026-06-01T00:00:00Z', jitProvisioningEnabled: true, trustEmailVerification: true });
  mockApi.providers.setEmailVerificationTrust.mockRejectedValue(new Error('Withdrawal failed; retry'));
  renderManagementWeb(<Routes><Route path="/providers/:providerId" element={<ProviderDetailPage />} /></Routes>, {
    auth: makeAuth({ permissions: ['providers:read', 'providers:write'] }), initialEntries: ['/providers/p1'],
  });
  await user.click(await screen.findByRole('tab', { name: 'Settings' }));
  expect(screen.getByText(/Users who lose verification must sign in again to OpenIdentityStack/)).toBeVisible();
  expect(screen.getByText('Existing app sessions')).toBeVisible();
  expect(screen.getByText('Already issued tokens')).toBeVisible();
  expect(screen.getByText(/Offline APIs may accept existing JWTs until expiry/)).toBeVisible();
  const toggle = screen.getByRole('switch', { name: 'Trust email verification' });
  await user.click(toggle);
  expect(mockApi.providers.setEmailVerificationTrust).not.toHaveBeenCalled();
  expect(screen.getByText(/Restoring trust won’t restore old proofs/)).toBeInTheDocument();
  expect(screen.getByText(/This action revokes affected credentials and sessions/i)).toBeInTheDocument();
  expect(toggle).toBeChecked();
  await user.click(screen.getByRole('button', { name: 'Withdraw trust' }));
  await waitFor(() => expect(mockApi.providers.setEmailVerificationTrust).toHaveBeenCalledWith('p1', false));
  await waitFor(() => expect(toggle).not.toBeDisabled());
  expect(toggle).toBeChecked();
});
