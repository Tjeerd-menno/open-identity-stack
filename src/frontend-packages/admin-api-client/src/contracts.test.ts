import { describe, expect, expectTypeOf, it, vi } from 'vitest';
import type { AdminApiClient, UpdateUserRequest, UpdateUserResponse } from './index';
import { createApplicationPermissionsContract, type PermissionManifestRequest } from './application-permissions';
import { createApplicationsContract, type CreateApplicationRequest } from './applications';
import { createAuditEntriesContract } from './audit-entries';
import { createGroupsContract } from './groups';
import { createProvidersContract } from './providers';
import { createRolesContract } from './roles';
import { createSessionsContract } from './sessions';
import { createSettingsContract } from './settings';
import { createUsersContract } from './users';

type MockClient = {
  get: ReturnType<typeof vi.fn>;
  post: ReturnType<typeof vi.fn>;
  put: ReturnType<typeof vi.fn>;
  patch: ReturnType<typeof vi.fn>;
  delete: ReturnType<typeof vi.fn>;
};

function createMockClient(): MockClient {
  return {
    get: vi.fn().mockResolvedValue({ items: [] }),
    post: vi.fn().mockResolvedValue({}),
    put: vi.fn().mockResolvedValue({}),
    patch: vi.fn().mockResolvedValue({}),
    delete: vi.fn().mockResolvedValue(undefined),
  };
}

function asAdminApiClient(client: MockClient): AdminApiClient {
  return client as unknown as AdminApiClient;
}

function expectCalls(mock: ReturnType<typeof vi.fn>, calls: readonly unknown[][]): void {
  expect(mock.mock.calls).toEqual(calls);
}

describe('Admin API domain contracts', () => {
  it('maps explicit resource identities and separate client ceilings to the application workflow', async () => {
    const client = createMockClient();
    const contract = createApplicationsContract(asAdminApiClient(client));
    const resource = { audience: 'https://orders.example.com', scope: 'orders', displayName: 'Orders', permissionNamespaces: ['orders'], enabled: true };
    const grant = { delegatedPermissions: ['orders:invoice:read'], applicationPermissions: [], expectedRevision: 2 };
    await contract.listProtectedResources();
    await contract.createProtectedResource(resource);
    await contract.configureProtectedResource('resource', { ...resource, expectedRevision: 3 });
    await contract.listClientResourceGrants('client');
    await contract.configureClientResourceGrant('client', 'resource', grant);
    await contract.revokeClientResourceGrant('client', 'resource', 2);
    expectCalls(client.get, [['/api/admin/applications/resources'], ['/api/admin/applications/client/resource-grants']]);
    expectCalls(client.post, [['/api/admin/applications/resources', resource]]);
    expectCalls(client.put, [['/api/admin/applications/resources/resource', { ...resource, expectedRevision: 3 }], ['/api/admin/applications/client/resource-grants/resource', grant]]);
    expectCalls(client.delete, [['/api/admin/applications/client/resource-grants/resource?expectedRevision=2']]);
  });
  it('maps application lifecycle and credential operations to their routes', async () => {
    const client = createMockClient();
    const contract = createApplicationsContract(asAdminApiClient(client));
    const application = {
      clientId: 'web',
      displayName: 'Web',
      profile: 'Web',
      clientType: 'Public',
      allowedGrantTypes: [],
      allowedScopes: [],
      redirectUris: [],
      postLogoutRedirectUris: [],
      requirePkce: true,
      requireConsent: false,
    } satisfies CreateApplicationRequest;

    await contract.getApplications({ page: 2, search: 'web' });
    await contract.getApplication('app-1');
    await contract.getApplicationProfilePolicies();
    await contract.createApplication(application);
    await contract.updateApplicationMetadata('app-1', { displayName: 'Updated' });
    await contract.configureApplicationOAuth('app-1', application);
    await contract.disableApplication('app-1');
    await contract.enableApplication('app-1');
    await contract.deleteApplication('app-1');
    await contract.listApplicationCredentials('app-1');
    await contract.addApplicationSecret('app-1', { revokeExisting: true });
    await contract.addApplicationCertificate('app-1', { thumbprint: 'thumbprint' });
    await contract.revokeApplicationCredential('app-1', 'credential-1');

    expectCalls(client.get, [
      ['/api/admin/applications', { page: 2, search: 'web' }],
      ['/api/admin/applications/app-1'],
      ['/api/admin/applications/policies/profiles'],
      ['/api/admin/applications/app-1/credentials'],
    ]);
    expectCalls(client.post, [
      ['/api/admin/applications', application],
      ['/api/admin/applications/app-1/disable'],
      ['/api/admin/applications/app-1/enable', undefined, undefined, { action: 'Enable application', effect: expect.stringContaining('app-1') }],
      ['/api/admin/applications/app-1/credentials/client-secrets', { revokeExisting: true }, undefined,
        { action: 'Generate and revoke existing secrets', effect: expect.stringContaining('Existing secrets will stop working') }],
      ['/api/admin/applications/app-1/credentials/certificates', { thumbprint: 'thumbprint' }, undefined,
        { action: 'Add certificate', effect: expect.stringContaining('thumbprint') }],
    ]);
    expectCalls(client.put, [['/api/admin/applications/app-1/oauth', application,
      { action: 'Update OAuth configuration', effect: expect.stringContaining('app-1') }]]);
    expectCalls(client.patch, [['/api/admin/applications/app-1', { displayName: 'Updated' }]]);
    expectCalls(client.delete, [
      ['/api/admin/applications/app-1'],
      ['/api/admin/applications/app-1/credentials/credential-1'],
    ]);
  });

  it('normalizes application-permission mutations and encodes maintainer query parameters', async () => {
    const client = createMockClient();
    client.post
      .mockResolvedValueOnce({ applicationId: 'registered-1' })
      .mockResolvedValueOnce({ id: 'registered-2' });
    const contract = createApplicationPermissionsContract(asAdminApiClient(client));
    const manifest = {
      manifest: {
        schemaVersion: '1.0.0',
        application: { id: 'inventory', displayName: 'Inventory', version: '1.0.0' },
        permissions: [{ key: 'inventory:read', displayName: 'Read inventory' }],
      },
      ownerId: 'owner-1',
      ownerType: 'User',
    } satisfies PermissionManifestRequest;

    await expect(contract.registerPermissionManifest(manifest)).resolves.toEqual({ id: 'registered-1' });
    await expect(contract.importPermissionManifestFromEndpoint('https://inventory.example/manifest')).resolves.toEqual({ id: 'registered-2' });
    await contract.getRegisteredApplications({ search: 'inventory' });
    await contract.getRegisteredApplication('registered-1');
    await contract.previewPermissionManifest('registered-1', manifest, 4);
    await contract.applyPermissionManifest('registered-1', manifest, 4);
    await contract.previewRemotePermissionManifest('registered-1', 5);
    await contract.applyRemotePermissionManifest('registered-1', 5);
    await contract.updateRegisteredApplication('registered-1', { displayName: 'Updated' });
    await contract.addApplicationPermission('registered-1', { permissionKey: 'inventory:write', displayName: 'Write inventory' });
    await contract.changeApplicationLifecycle('registered-1', { status: 'Disabled', acknowledgeDependencies: true });
    await contract.transferApplicationOwnership('registered-1', { ownerId: 'owner-2', ownerType: 'Group' });
    await contract.addDelegatedMaintainer('registered-1', { principalId: 'user/2', principalType: 'User' });
    await contract.removeDelegatedMaintainer('registered-1', 'user/2', 7);
    await contract.getAssignablePermissionCatalog({ page: 2 });
    await contract.getApplicationPermissionHistory({ applicationIdentifier: 'inventory' });
    await contract.getApplicationPermissionDiagnostics();
    await contract.updateRemovedPermissionReplacement('permission-1', { replacementFullPermissionKey: 'inventory:read' });
    await contract.getPermissionDependencies('permission-1');

    expectCalls(client.get, [
      ['/api/admin/application-permissions/applications', { search: 'inventory' }],
      ['/api/admin/application-permissions/applications/registered-1'],
      ['/api/admin/application-permissions/catalog', { page: 2 }],
      ['/api/admin/application-permissions/history', { applicationIdentifier: 'inventory' }],
      ['/api/admin/application-permissions/diagnostics'],
      ['/api/admin/application-permissions/permissions/permission-1/dependencies'],
    ]);
    expectCalls(client.post, [
      ['/api/admin/application-permissions/applications', manifest],
      ['/api/admin/application-permissions/applications/import', { endpoint: 'https://inventory.example/manifest' }],
      ['/api/admin/application-permissions/applications/registered-1/manifest/preview', {
        manifest: manifest.manifest,
        concurrencyToken: 4,
      }],
      ['/api/admin/application-permissions/applications/registered-1/manifest', {
        manifest: manifest.manifest,
        concurrencyToken: 4,
      }],
      ['/api/admin/application-permissions/applications/registered-1/import/preview', { concurrencyToken: 5 }],
      ['/api/admin/application-permissions/applications/registered-1/import', { concurrencyToken: 5 }],
      ['/api/admin/application-permissions/applications/registered-1/permissions', {
        permissionKey: 'inventory:write',
        displayName: 'Write inventory',
      }],
      ['/api/admin/application-permissions/applications/registered-1/lifecycle', {
        status: 'Disabled',
        acknowledgeDependencies: true,
      }],
      ['/api/admin/application-permissions/applications/registered-1/ownership', {
        ownerId: 'owner-2',
        ownerType: 'Group',
      }],
      ['/api/admin/application-permissions/applications/registered-1/maintainers', {
        principalId: 'user/2',
        principalType: 'User',
      }],
    ]);
    expectCalls(client.patch, [
      ['/api/admin/application-permissions/applications/registered-1', { displayName: 'Updated' }],
      ['/api/admin/application-permissions/permissions/permission-1/replacement', {
        replacementFullPermissionKey: 'inventory:read',
      }],
    ]);
    expectCalls(client.delete, [
      ['/api/admin/application-permissions/applications/registered-1/maintainers/user%2F2', { concurrencyToken: 7 }],
    ]);
  });

  it('normalizes group member identifiers while mapping group operations', async () => {
    const client = createMockClient();
    client.get.mockImplementation((path: string) =>
      Promise.resolve(
        path.endsWith('/members')
          ? {
              items: [{ id: 'user-1', email: 'ada@example.com', displayName: 'Ada' }],
              nextPageToken: 'next-page',
            }
          : { items: [] }
      )
    );
    const contract = createGroupsContract(asAdminApiClient(client));

    await contract.getGroups({ page: 1 });
    await contract.getGroup('group-1');
    await contract.createGroup({ name: 'Operators' });
    await contract.updateGroup('group-1', { name: 'Admins' });
    await contract.deleteGroup('group-1');
    const members = await contract.getGroupMembers('group-1', { pageSize: 10 });
    await contract.addMemberToGroup('group-1', 'user-1');
    await contract.removeMemberFromGroup('group-1', 'user-1');
    await contract.getGroupMappings('group-1');
    await contract.addGroupMapping('group-1', { type: 'Role', value: 'role-1' }, 'Operator (ops)');
    await contract.removeGroupMapping('group-1', 'mapping-1');

    expect(members).toEqual({
      items: [{ id: 'user-1', userId: 'user-1', email: 'ada@example.com', displayName: 'Ada' }],
      nextPageToken: 'next-page',
    });
    expectCalls(client.get, [
      ['/api/admin/groups', { page: 1 }],
      ['/api/admin/groups/group-1'],
      ['/api/admin/groups/group-1/members', { pageSize: 10 }],
      ['/api/admin/groups/group-1/mappings'],
    ]);
    expectCalls(client.post, [
      ['/api/admin/groups', { name: 'Operators' }],
      ['/api/admin/groups/group-1/members/user-1', undefined, undefined,
        { action: 'Add member', effect: expect.stringMatching(/user-1.*group-1/) }],
      ['/api/admin/groups/group-1/mappings', { type: 'Role', value: 'role-1' }, undefined,
        { action: 'Add group mapping', effect: expect.stringMatching(/Operator \(ops\).*group-1/) }],
    ]);
    expectCalls(client.patch, [['/api/admin/groups/group-1', { name: 'Admins' }]]);
    expectCalls(client.delete, [
      ['/api/admin/groups/group-1'],
      ['/api/admin/groups/group-1/members/user-1'],
      ['/api/admin/groups/group-1/mappings/mapping-1'],
    ]);
  });

  it('puts a profile without a display name and returns the update receipt', async () => {
    const client = createMockClient();
    const contract = createUsersContract(asAdminApiClient(client));
    const request = { profile: { givenName: 'Ada', address: { locality: 'London' } } } satisfies UpdateUserRequest;
    const receipt = { userId: 'user-1', updatedAt: '2026-12-12T10:00:00Z' } satisfies UpdateUserResponse;
    client.put.mockResolvedValueOnce(receipt);

    const result = await contract.updateUser('user-1', request);

    expectCalls(client.put, [['/api/admin/users/user-1', request]]);
    expectTypeOf(result).toEqualTypeOf<typeof receipt>();
    expect(result).toEqual(receipt);
  });

  it('normalizes both supported user role and upstream identity response shapes', async () => {
    const client = createMockClient();
    client.get
      .mockResolvedValueOnce({ items: [] })
      .mockResolvedValueOnce({})
      .mockResolvedValueOnce({ userId: 'user-1', roles: [{ id: 'role-1', name: 'operator' }] })
      .mockResolvedValueOnce([{ id: 'role-2', name: 'auditor' }])
      .mockResolvedValueOnce([])
      .mockResolvedValueOnce({ items: [{ providerId: 'provider-1', subject: 'sub-1' }] })
      .mockResolvedValueOnce([{ providerId: 'provider-2', subject: 'sub-2' }]);
    const contract = createUsersContract(asAdminApiClient(client));

    await contract.getUsers({ search: 'ada' });
    await contract.getUser('user-1');
    await contract.createUser({ email: 'ada@example.com', displayName: 'Ada', password: 'Password123!' });
    await contract.updateUser('user-1', { displayName: 'Ada Lovelace' });
    await contract.disableUser('user-1', { reason: 'operator request' });
    await contract.enableUser('user-1');
    await contract.deleteUser('user-1');
    await contract.resetUserPassword('user-1', { newPassword: 'NewPassword123!' });
    await expect(contract.getUserRoles('user-1')).resolves.toEqual([{ id: 'role-1', name: 'operator' }]);
    await expect(contract.getUserRoles('user-1')).resolves.toEqual([{ id: 'role-2', name: 'auditor' }]);
    await contract.assignUserRole('user-1', 'role-1');
    await contract.assignTemporaryRole('user-1', 'role-2', 30, 'Coverage', { role: 'Reviewer', user: 'Ada (ada@example.com)' });
    await contract.unassignUserRole('user-1', 'role-1');
    await contract.getUserGroups('user-1');
    await expect(contract.getUserUpstreamIdentities('user-1')).resolves.toEqual([{ providerId: 'provider-1', subject: 'sub-1' }]);
    await expect(contract.getUserUpstreamIdentities('user-1')).resolves.toEqual([{ providerId: 'provider-2', subject: 'sub-2' }]);
    expect(contract).not.toHaveProperty('linkUserUpstreamIdentity');
    await contract.unlinkUserUpstreamIdentity('user-1', 'provider-1');
    await contract.updateInvitation('user-1', 'cancel');
    await contract.updateInvitation('user-1', 'resend');
    await contract.requirePasswordChange('user-1');

    expectCalls(client.get, [
      ['/api/admin/users', { search: 'ada' }],
      ['/api/admin/users/user-1'],
      ['/api/admin/users/user-1/roles'],
      ['/api/admin/users/user-1/roles'],
      ['/api/admin/users/user-1/groups'],
      ['/api/admin/users/user-1/upstream-identities'],
      ['/api/admin/users/user-1/upstream-identities'],
    ]);
    expectCalls(client.post, [
      ['/api/admin/users', { email: 'ada@example.com', displayName: 'Ada', password: 'Password123!' }],
      ['/api/admin/users/user-1/disable', { reason: 'operator request' }],
      ['/api/admin/users/user-1/enable', undefined, undefined, { action: 'Enable user', effect: expect.stringContaining('user-1') }],
      ['/api/admin/users/user-1/reset-password', { newPassword: 'NewPassword123!' }, undefined,
        { action: 'Reset password', effect: 'Replace the password for user user-1. Their current password will stop working.' }],
      ['/api/admin/users/user-1/roles/role-1', undefined, undefined,
        { action: 'Assign permanent role', effect: expect.stringMatching(/role-1.*user-1.*no expiry/) }],
      ['/api/admin/users/user-1/roles/role-2/temporary', { durationMinutes: 30, reason: 'Coverage' }, undefined,
        { action: 'Grant temporary access', effect: expect.stringMatching(/Reviewer.*role-2.*Ada.*ada@example.com.*user-1.*expires 30 minutes/) }],
      ['/api/admin/users/user-1/invitations/cancel', undefined, undefined,
        { action: 'Cancel invitation', effect: expect.stringContaining('user-1') }],
      ['/api/admin/users/user-1/invitations/resend', undefined, undefined,
        { action: 'Resend invitation', effect: expect.stringContaining('user-1') }],
      ['/api/admin/users/user-1/require-password-change', undefined, undefined,
        { action: 'Require password change', effect: expect.stringContaining('user-1') }],
    ]);
    expectCalls(client.put, [['/api/admin/users/user-1', { displayName: 'Ada Lovelace' }]]);
    expectCalls(client.delete, [
      ['/api/admin/users/user-1'],
      ['/api/admin/users/user-1/roles/role-1'],
      ['/api/admin/users/user-1/upstream-identities/provider-1'],
    ]);
  });

  it('maps provider, role, session, settings, and audit routes', async () => {
    const client = createMockClient();
    const providers = createProvidersContract(asAdminApiClient(client));
    const roles = createRolesContract(asAdminApiClient(client));
    const sessions = createSessionsContract(asAdminApiClient(client));
    const settings = createSettingsContract(asAdminApiClient(client));
    const audit = createAuditEntriesContract(asAdminApiClient(client));

    await providers.getProviders(true);
    await providers.getProvider('provider-1');
    await providers.createProvider({ name: 'github', authority: 'https://github.com', clientId: 'client-1' });
    await providers.updateProvider('provider-1', { displayName: 'GitHub' });
    await providers.enableProvider('provider-1');
    await providers.disableProvider('provider-1');
    await providers.deleteProvider('provider-1');
    await roles.getRoles({ search: 'operator' });
    await roles.getRole('role-1');
    await roles.createRole({ name: 'operator', displayName: 'Operator', permissions: [], acknowledgeWildcardGrant: false });
    await roles.updateRole('role-1', { displayName: 'Operator', permissions: [], acknowledgeWildcardGrant: false });
    await roles.deleteRole('role-1');
    await roles.getPlatformPermissionCatalog();
    await sessions.getSessions({ status: 'Active' });
    await sessions.getSession('session-1');
    await sessions.revokeSession('session-1');
    await sessions.revokeAllUserSessions('user-1');
    await settings.getAuthenticationSettings();
    await settings.getIdentityHealth(2, 1, 'expiring');
    await settings.getAuthenticationProviders();
    await settings.setDefaultProvider({ providerId: 'provider-1' });
    await settings.setLocalFallback({ enabled: true });
    await audit.getAuditEntries({ action: 'user.updated', userId: 'user-1' });
    await audit.getAuditActions();

    expectCalls(client.get, [
      ['/api/admin/providers', { includeDisabled: true }],
      ['/api/admin/providers/provider-1'],
      ['/api/admin/roles', { search: 'operator' }],
      ['/api/admin/roles/role-1'],
      ['/api/admin/permissions/platform'],
      ['/api/admin/sessions', { status: 'Active' }],
      ['/api/admin/sessions/session-1'],
      ['/api/admin/authentication-settings'],
      ['/api/admin/identity-health', { credentialPage: 2, grantPage: 1, credentialStatus: 'expiring' }],
      ['/api/admin/authentication-settings/providers'],
      ['/api/admin/audit-entries', { action: 'user.updated', userId: 'user-1' }],
      ['/api/admin/audit-entries/actions'],
    ]);
    expectCalls(client.post, [
      ['/api/admin/providers', { name: 'github', authority: 'https://github.com', clientId: 'client-1' }],
      ['/api/admin/providers/provider-1/enable'],
      ['/api/admin/providers/provider-1/disable'],
      ['/api/admin/roles', { name: 'operator', displayName: 'Operator', permissions: [], acknowledgeWildcardGrant: false }, undefined,
        { action: 'Create role', effect: expect.stringContaining('operator') }],
    ]);
    expectCalls(client.patch, [['/api/admin/providers/provider-1', { displayName: 'GitHub' }]]);
    expectCalls(client.put, [
      ['/api/admin/roles/role-1', { displayName: 'Operator', permissions: [], acknowledgeWildcardGrant: false },
        { action: 'Update role', effect: expect.stringContaining('role-1') }],
      ['/api/admin/authentication-settings/default-provider', { providerId: 'provider-1' }],
      ['/api/admin/authentication-settings/local-fallback', { enabled: true }],
    ]);
    expectCalls(client.delete, [
      ['/api/admin/providers/provider-1'],
      ['/api/admin/roles/role-1'],
      ['/api/admin/sessions/session-1'],
      ['/api/admin/users/user-1/sessions'],
    ]);
  });
});
