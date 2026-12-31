import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { mockApi, resetApiMocks } from '@/test/mock-api';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { AuthenticationSettingsPage } from './AuthenticationSettingsPage';
import { ProvidersPage } from './ProvidersPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithStringError);

it('keeps the page heading and retries failed settings without refetching providers', async () => {
  resetApiMocks();
  mockApi.settings.getAuthenticationSettings.mockRejectedValueOnce(new Error('Offline')).mockResolvedValue({
    defaultProviderId: 'p1', isLocalDefault: false, localFallbackEnabled: true, updatedAt: '2026-09-01',
  });
  mockApi.settings.getAuthenticationProviders.mockResolvedValue([{ id: 'p1', displayName: 'Workforce' }]);
  renderManagementWeb(<AuthenticationSettingsPage />);
  expect(await screen.findByText('Could not load authentication settings')).toBeVisible();
  expect(screen.getByRole('heading', { name: 'Authentication settings' })).toBeVisible();
  await userEvent.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByRole('combobox', { name: 'Default provider' })).toHaveValue('Workforce');
  expect(mockApi.settings.getAuthenticationProviders).toHaveBeenCalledOnce();
});

it('retains the configured provider ID while its name is unavailable and retries only the list', async () => {
  resetApiMocks();
  const user = userEvent.setup();
  mockApi.settings.getAuthenticationSettings.mockResolvedValue({
    defaultProviderId: 'p1', isLocalDefault: false, localFallbackEnabled: true, updatedAt: '2026-09-01',
  });
  mockApi.settings.getAuthenticationProviders.mockRejectedValueOnce(new Error('Unavailable'))
    .mockResolvedValue([{ id: 'p1', displayName: 'Workforce' }]);
  renderManagementWeb(<AuthenticationSettingsPage />);
  const provider = await screen.findByRole('combobox', { name: 'Default provider' });
  expect(provider).toHaveValue('p1');
  expect(provider).toBeDisabled();
  await user.click(await screen.findByRole('button', { name: 'Retry' }));
  await waitFor(() => expect(provider).toHaveValue('Workforce'));
  expect(provider).toBeEnabled();
  expect(mockApi.settings.getAuthenticationSettings).toHaveBeenCalledOnce();
});

it('reviews the sign-in route and local fallback before changing either', async () => {
  resetApiMocks();
  const user = userEvent.setup();
  mockApi.settings.getAuthenticationSettings.mockResolvedValue({
    defaultProviderId: 'p1', isLocalDefault: false, localFallbackEnabled: true, updatedAt: '2026-09-01',
  });
  mockApi.settings.getAuthenticationProviders.mockResolvedValue([{ id: 'p1', displayName: 'Workforce' }, { id: 'p2', displayName: 'Partners' }]);
  renderManagementWeb(<AuthenticationSettingsPage />);
  await user.click(await screen.findByRole('combobox', { name: 'Default provider' }));
  await user.click(await screen.findByRole('option', { name: 'Partners' }));
  expect(await screen.findByRole('dialog')).toHaveTextContent('Partners instead of Workforce');
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(mockApi.settings.setDefaultProvider).not.toHaveBeenCalled();
  await user.click(screen.getByRole('switch', { name: 'Local password fallback' }));
  expect(await screen.findByRole('dialog')).toHaveTextContent('will no longer');
  expect(mockApi.settings.setLocalFallback).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: 'Apply sign-in change' }));
  await waitFor(() => expect(mockApi.settings.setLocalFallback).toHaveBeenCalledWith({ enabled: false }));
});

it('masks new provider secrets and explains the default provisioning behavior', async () => {
  resetApiMocks();
  const user = userEvent.setup();
  mockApi.providers.getProviders.mockResolvedValue([]);
  renderManagementWeb(<ProvidersPage />, { auth: makeAuth() });
  await user.click(screen.getByRole('button', { name: 'Add provider' }));
  expect(await screen.findByLabelText('Client secret')).toHaveAttribute('type', 'password');
  expect(screen.getByRole('switch', { name: /Create accounts at first sign-in/ })).toBeChecked();
  expect(screen.getByText(/provisioning creates a local account/)).toBeVisible();
});
