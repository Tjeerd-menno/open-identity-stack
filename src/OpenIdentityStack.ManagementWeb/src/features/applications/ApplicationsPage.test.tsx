import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, page, resetApiMocks } from '@/test/mock-api';
import { ApplicationsPage } from './ApplicationsPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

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
    const create = screen.getByRole('button', { name: 'Create application' });
    expect(screen.getByLabelText('Search applications').compareDocumentPosition(create)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
    expect(create.compareDocumentPosition(screen.getByRole('link', { name: 'OIDC Playground' }))).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
    expect(screen.getByRole('link', { name: 'OIDC Playground' })).toHaveAttribute('href', expect.stringMatching(/\/playground$/));
  });

  it('shows profile labels in options and applied filters while submitting the API value', async () => {
    renderManagementWeb(<ApplicationsPage />, { auth: makeAuth() });

    expect(await screen.findByText('Northwind Web')).toBeInTheDocument();
    expect(screen.getByLabelText('Status')).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Single page' })).toHaveValue('SinglePage');
    await userEvent.selectOptions(screen.getByLabelText('Profile'), 'Machine-to-machine');
    expect(screen.getAllByText('Machine-to-machine')).toHaveLength(2);
    expect(mockApi.applications.getApplications).toHaveBeenLastCalledWith(expect.objectContaining({ profile: 'MachineToMachine' }));
  });

  it('keeps entered client details through a failed profile lookup and requires a selectable policy', async () => {
    const user = userEvent.setup();
    mockApi.applications.getApplicationProfilePolicies.mockRejectedValueOnce(new Error('Profiles unavailable'))
      .mockResolvedValue([{ applicationProfile: 'Web', isSelectable: false }, {
        applicationProfile: 'Native', isSelectable: true, defaultGrantTypes: ['authorization_code'], requiresRedirectUris: true,
      }]);
    renderManagementWeb(<ApplicationsPage />, { auth: makeAuth() });
    await user.click(await screen.findByRole('button', { name: 'Create application' }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(await dialog.findByText('Profiles unavailable')).toBeVisible();
    await waitFor(() => expect(dialog.getByLabelText(/Display name/)).toHaveFocus());
    expect(dialog.queryByText(/Machine-to-machine clients/)).toBeNull();
    const submit = dialog.getByRole('button', { name: 'Create application' });
    expect(submit).toBeDisabled();
    await user.type(dialog.getByLabelText(/Client ID/), 'new-client');
    await user.click(dialog.getByRole('button', { name: 'Retry' }));
    const profile = await dialog.findByRole('combobox');
    expect(submit).toBeDisabled();
    expect(dialog.getByLabelText(/Client ID/)).toHaveValue('new-client');
    await user.click(profile);
    await user.keyboard('{ArrowDown}{Enter}');
    expect(submit).toBeEnabled();
  });

  it('explains where sign-in runs and describes optional PKCE consistently', async () => {
    mockApi.applications.getApplicationProfilePolicies.mockResolvedValue(['Web', 'SinglePage'].map(profile => ({
      applicationProfile: profile, isSelectable: true, defaultGrantTypes: ['authorization_code'],
      requiresRedirectUris: true, defaultRequirePkce: profile === 'SinglePage',
    })));
    renderManagementWeb(<ApplicationsPage />, { auth: makeAuth() });
    await userEvent.click(await screen.findByRole('button', { name: 'Create application' }));
    const dialog = within(await screen.findByRole('dialog'));
    const profile = await dialog.findByRole('combobox');
    expect(profile).toHaveAccessibleDescription(/server handles sign-in/);
    expect(dialog.getByText('Not required')).toBeVisible();
    await userEvent.click(profile);
    await userEvent.click(within(await screen.findByRole('listbox')).getByRole('option', { name: 'Single page' }));
    expect(profile).toHaveAccessibleDescription(/directly in the browser/);
    expect(dialog.getByText('Required')).toBeVisible();
  });

  it('creates a confidential application without requesting a one-time credential', async () => {
    const user = userEvent.setup();
    mockApi.applications.getApplicationProfilePolicies.mockResolvedValue([{
      applicationProfile: 'Web', isSelectable: true, defaultClientProfile: 'Confidential',
      defaultGrantTypes: ['authorization_code'], requiresRedirectUris: true,
    }]);
    mockApi.applications.createApplication.mockResolvedValue({ id: 'a2', clientId: 'example-client', initialSecret: null });
    renderManagementWeb(<ApplicationsPage />, { auth: makeAuth() });

    await user.click(await screen.findByRole('button', { name: 'Create application' }));
    const dialog = within(await screen.findByRole('dialog'));
    await user.type(dialog.getByLabelText(/Display name/), 'Example');
    await user.type(dialog.getByLabelText(/Client ID/), 'example-client');
    await user.type(await dialog.findByPlaceholderText('https://app.example.com/callback'), 'https://example.test/cb');
    await user.click(dialog.getByRole('button', { name: 'Create application' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(await screen.findByRole('link', { name: 'Open configuration' })).toHaveAttribute('href', '/applications/a2');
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
