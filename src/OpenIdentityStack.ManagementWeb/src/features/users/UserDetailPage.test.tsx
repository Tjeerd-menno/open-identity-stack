import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Route, Routes } from 'react-router';
import { makeAuth, renderManagementWeb } from '@/test/render';
import { mockApi, mockTwoRolePages, page, resetApiMocks } from '@/test/mock-api';
import { UserDetailPage } from './UserDetailPage';

vi.mock('@/lib/api', async () => (await import('@/test/mock-api')).apiWithErrorMessage);

beforeEach(() => {
  resetApiMocks();
  mockApi.users.getUser.mockResolvedValue({
    id: 'u1',
    email: 'ada@northwind.io',
    displayName: 'Ada Lovelace',
    status: 'Active',
    createdAt: '2026-06-01T00:00:00Z',
    mfaEnabled: false,
    lastLoginAt: null,
    modifiedAt: null,
    profile: {},
  });
  mockApi.users.getOnboarding.mockResolvedValue({ id: 'u1', displayName: 'Ada', state: 'No pending invitation', expiresAt: null });
  mockApi.users.getUserRoles.mockResolvedValue([]);
  mockApi.users.getUserGroups.mockResolvedValue([]);
  mockApi.users.getUserUpstreamIdentities.mockResolvedValue([]);
  mockApi.roles.getRoles.mockResolvedValue(page([]));
  mockApi.providers.getProviders.mockResolvedValue([]);
});

function renderDetail(auth = makeAuth()) {
  return renderManagementWeb(
    <Routes>
      <Route path="/users/:userId" element={<UserDetailPage />} />
    </Routes>,
    { auth, initialEntries: ['/users/u1'] }
  );
}

describe('UserDetailPage', () => {
  it('gates invite control independently of password reset permission', async () => {
    mockApi.users.getOnboarding.mockResolvedValue({ id: 'u1', displayName: 'Ada', state: 'Pending', expiresAt: '2027-01-02T03:04:00Z' });
    renderDetail(makeAuth({ permissions: ['users:read', 'users:reset-password'] }));
    expect(await screen.findByText(/Sign-in setup · Pending/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /resend invitation/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /cancel invitation/i })).not.toBeInTheDocument();
  });

  it('gates mandatory password change separately from write access', async () => {
    renderDetail(makeAuth({ permissions: ['users:read', 'users:write'] }));
    await screen.findByText(/Sign-in setup/);
    expect(screen.queryByRole('button', { name: /require password change/i })).not.toBeInTheDocument();
  });
  it('requires an audit reason for temporary access and shows the granted expiry', async () => {
    const user = userEvent.setup();
    const role = { id: 'ops', name: 'ops', displayName: 'Operations', isSystemRole: false, isActive: true, permissions: [] };
    mockApi.roles.getRoles.mockResolvedValue(page([role]));
    mockApi.users.assignTemporaryRole.mockImplementation(async () => {
      mockApi.users.getUserRoles.mockResolvedValue([{ ...role, assignedUntil: new Date(Date.now() + 900000).toISOString() }]);
    });
    renderDetail();
    await user.click(await screen.findByRole('tab', { name: /roles/i }));
    await user.type(screen.getByPlaceholderText('Select a role'), 'Operations');
    await user.click(await screen.findByRole('option', { name: 'Operations' }));
    await user.click(screen.getByRole('combobox', { name: 'Access duration' }));
    await user.click(await screen.findByRole('option', { name: '15 minutes' }));
    const grant = screen.getByRole('button', { name: 'Grant temporary access' });
    expect(grant).toBeDisabled();
    await user.type(screen.getByLabelText(/Reason for access/), ' INC-42 ');
    await user.click(grant);
    expect(await screen.findByText(/Temporary · expires/)).toBeInTheDocument();
    expect(mockApi.users.assignTemporaryRole).toHaveBeenCalledWith('u1', 'ops', 15, 'INC-42');
    expect(mockApi.users.assignUserRole).not.toHaveBeenCalled();
  });

  it('assigns a role beyond the first page of available roles', async () => {
    const user = userEvent.setup();
    mockTwoRolePages();
    mockApi.users.assignUserRole.mockResolvedValue(undefined);
    renderDetail();

    await user.click(await screen.findByRole('tab', { name: /roles/i }));
    await user.type(screen.getByPlaceholderText('Select a role'), 'Role 100');
    await user.click(await screen.findByRole('option', { name: 'Role 100' }));
    await user.click(screen.getByRole('button', { name: 'Assign' }));

    await waitFor(() => expect(mockApi.users.assignUserRole).toHaveBeenCalledWith('u1', 'role-100'));
  });

  it.each([
    { name: 'unrestricted', permissions: ['*'] },
    { name: 'user write', permissions: ['users:read', 'users:write'] },
  ])('does not offer raw identity linking to a $name operator', async ({ permissions }) => {
    const user = userEvent.setup();
    renderDetail(makeAuth({ permissions }));

    await user.click(await screen.findByRole('tab', { name: /upstream identities/i }));

    expect(screen.queryByRole('button', { name: /^link$/i })).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/^provider(?: id)?$/i)).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/^subject$/i)).not.toBeInTheDocument();
    expect(screen.getByText(/linking an existing account requires proof of account ownership/i)).toBeInTheDocument();
    expect(mockApi.providers.getProviders).not.toHaveBeenCalled();
  });

  it('retains linked identities and allows authorized unlinking', async () => {
    const user = userEvent.setup();
    mockApi.users.getUserUpstreamIdentities.mockResolvedValue([
      { providerId: 'p1', providerName: 'Example provider', subjectId: 'existing-subject', associationEvidence: 'NewAccountProvisioning', isQuarantined: false },
    ]);
    mockApi.users.unlinkUserUpstreamIdentity.mockResolvedValue(undefined);
    renderDetail(makeAuth({ permissions: ['users:read', 'users:write'] }));

    await user.click(await screen.findByRole('tab', { name: /upstream identities/i }));
    expect(await screen.findByText('existing-subject')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Unlink Example provider' }));

    await waitFor(() => expect(mockApi.users.unlinkUserUpstreamIdentity).toHaveBeenCalledWith('u1', 'p1'));
  });

  it('keeps quarantined evidence visible without offering unlink or trust controls', async () => {
    mockApi.users.getUserUpstreamIdentities.mockResolvedValue([{ providerId: 'p1', providerName: 'Legacy provider', subjectId: 'legacy', associationEvidence: 'Unknown', isQuarantined: true }]);
    renderDetail();
    await screen.findByRole('heading', { name: 'Ada Lovelace' });
    await userEvent.click(screen.getByRole('tab', { name: /upstream identities/i }));
    expect(await screen.findByText('Quarantined — authentication and migration blocked')).toBeInTheDocument();
    expect(screen.getByText('Evidence: Unknown')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Unlink Legacy provider' })).not.toBeInTheDocument();
  });
  it('renders the user header and profile fields', async () => {
    renderDetail();

    expect(await screen.findByRole('heading', { name: 'Ada Lovelace' })).toBeInTheDocument();
    expect(screen.getAllByText('ada@northwind.io').length).toBeGreaterThan(0);
    expect(screen.getByRole('tab', { name: /profile/i })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /roles/i })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: /upstream identities/i })).toBeInTheDocument();
  });

  it('distinguishes email evidence from providers that share an issuer', async () => {
    mockApi.users.getUser.mockResolvedValue({
      id: 'u1',
      email: 'ada@northwind.io',
      displayName: 'Ada Lovelace',
      status: 'Active',
      createdAt: '2026-06-01T00:00:00Z',
      mfaEnabled: false,
      lastLoginAt: null,
      modifiedAt: null,
      profile: {},
      emailVerified: true,
      emailVerificationEvidence: [
        { email: 'ada@northwind.io', providerId: 'provider-one', issuer: 'https://issuer.example', verifiedAt: '2026-06-02T00:00:00Z', withdrawnAt: null },
        { email: 'ada@northwind.io', providerId: 'provider-two', issuer: 'https://issuer.example', verifiedAt: '2026-06-03T00:00:00Z', withdrawnAt: null },
      ],
    });

    renderDetail();

    expect(await screen.findByText(/provider-one/)).toBeInTheDocument();
    expect(screen.getByText(/provider-two/)).toBeInTheDocument();
  });

  it('offers reset and disable actions gated on their granular permissions', async () => {
    renderDetail(makeAuth({ permissions: ['users:read', 'users:reset-password', 'users:disable'] }));

    expect(await screen.findByRole('button', { name: /reset password/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /disable user/i })).toBeInTheDocument();
  });

  it('does not show reset/disable to a write-only operator lacking the granular grants', async () => {
    renderDetail(makeAuth({ permissions: ['users:read', 'users:write'] }));

    expect(await screen.findByRole('heading', { name: 'Ada Lovelace' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /reset password/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /disable user/i })).not.toBeInTheDocument();
  });

  it('hides write actions for read-only operators', async () => {
    renderDetail(makeAuth({ permissions: ['users:read'] }));

    expect(await screen.findByRole('heading', { name: 'Ada Lovelace' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /reset password/i })).not.toBeInTheDocument();
  });

  it('defers fetching the assignable role catalog until the Roles tab is opened', async () => {
    const user = userEvent.setup();
    renderDetail();

    expect(await screen.findByRole('heading', { name: 'Ada Lovelace' })).toBeInTheDocument();
    expect(mockApi.roles.getRoles).not.toHaveBeenCalled();

    await user.click(screen.getByRole('tab', { name: /roles/i }));
    await waitFor(() => expect(mockApi.roles.getRoles).toHaveBeenCalledOnce());
  });
});
