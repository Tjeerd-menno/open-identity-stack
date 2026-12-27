import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { ApplicationsPage } from './ApplicationsPage';

vi.mock('@/lib/api', async () => {
  const { mockApi } = await import('@/test/mock-api');
  return {
    api: mockApi,
    getApiErrorMessage: (error: unknown) => (error instanceof Error ? error.message : String(error)),
    isApiError: () => false,
  };
});

beforeEach(() => {
  resetApiMocks();
  mockApi.applications.getApplications.mockResolvedValue(
    page([
      {
        id: 'a1',
        clientId: 'northwind-web',
        displayName: 'Northwind Web',
        profile: 'Web',
        clientType: 'Confidential',
        status: 'Active',
        allowedGrantTypes: ['authorization_code'],
        credentialCount: 1,
        createdAt: '2026-06-01T00:00:00Z',
        modifiedAt: null,
      },
    ])
  );
});

describe('ApplicationsPage', () => {
  it('renders applications with the client id and profile', async () => {
    renderManagementWeb(<ApplicationsPage />, { auth: makeAuth() });

    expect(await screen.findByText('Northwind Web')).toBeInTheDocument();
    expect(screen.getByText('northwind-web')).toBeInTheDocument();
    expect(screen.getByText('Confidential')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'OIDC Playground' })).toHaveAttribute('href', expect.stringMatching(/\/playground$/));
  });

  it('exposes profile and status filters', async () => {
    renderManagementWeb(<ApplicationsPage />, { auth: makeAuth() });

    expect(await screen.findByText('Northwind Web')).toBeInTheDocument();
    expect(screen.getByLabelText('Profile')).toBeInTheDocument();
    expect(screen.getByLabelText('Status')).toBeInTheDocument();
  });

  it('creates a confidential application without requesting a one-time credential', async () => {
    const user = userEvent.setup();
    mockApi.applications.getApplicationProfilePolicies.mockResolvedValue([{
      applicationProfile: 'Web', isSelectable: true, defaultClientProfile: 'Confidential',
      defaultGrantTypes: ['authorization_code'], requiresRedirectUris: true,
    }]);
    mockApi.applications.createApplication.mockResolvedValue({ initialSecret: null });
    renderManagementWeb(<ApplicationsPage />, { auth: makeAuth() });

    await user.click(await screen.findByRole('button', { name: 'Create application' }));
    const dialog = within(await screen.findByRole('dialog'));
    await user.type(dialog.getByLabelText(/Display name/), 'Example');
    await user.type(dialog.getByLabelText(/Client ID/), 'example-client');
    await user.type(await dialog.findByPlaceholderText('https://app.example.com/callback'), 'https://example.test/cb');
    await user.click(dialog.getByRole('button', { name: 'Create application' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    const [request] = mockApi.applications.createApplication.mock.calls[0];
    expect(request).toMatchObject({ clientId: 'example-client', clientType: 'Confidential' });
    expect(request).not.toHaveProperty('initialCredential');
    expect(mockApi.applications.addApplicationSecret).not.toHaveBeenCalled();
    expect(mockApi.applications.getApplications).toHaveBeenCalledTimes(2);
  });

  it('hides Create application for read-only operators', async () => {
    renderManagementWeb(<ApplicationsPage />, { auth: makeAuth({ permissions: ['applications:read'] }) });

    expect(await screen.findByText('Northwind Web')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /create application/i })).not.toBeInTheDocument();
  });
});
