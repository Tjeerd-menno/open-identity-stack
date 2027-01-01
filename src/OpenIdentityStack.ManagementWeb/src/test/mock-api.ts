import { vi } from 'vitest';

/**
 * A vitest mock of the `@/lib/api` `api` object. Tests import this and configure
 * return values; mock `@/lib/api` to serve it via:
 *
 *   vi.mock('@/lib/api', async () => {
 *     const { mockApi } = await import('@/test/mock-api');
 *     return { api: mockApi, getApiErrorMessage: (e: unknown) => ..., isApiError: () => false };
 *   });
 */
export const mockApi = {
  reviews: { list: vi.fn(), page: vi.fn(), create: vi.fn(), transition: vi.fn(), assign: vi.fn(), preview: vi.fn(), decide: vi.fn(), apply: vi.fn(), export: vi.fn() },
  provisioning: { inventory: vi.fn(), history: vi.fn(), preview: vi.fn(), apply: vi.fn() },
  users: {
    getUsers: vi.fn(),
    getUser: vi.fn(),
    createUser: vi.fn(),
    inviteUser: vi.fn(),
    updateInvitation: vi.fn(),
    requirePasswordChange: vi.fn(),
    getOnboarding: vi.fn(),
    updateUser: vi.fn(),
    disableUser: vi.fn(),
    enableUser: vi.fn(),
    deleteUser: vi.fn(),
    resetUserPassword: vi.fn(),
    getUserRoles: vi.fn(),
    getAccessRequests: vi.fn(),
    reviewAccessRequest: vi.fn(),
    assignTemporaryRole: vi.fn(),
    assignUserRole: vi.fn(),
    unassignUserRole: vi.fn(),
    getUserGroups: vi.fn(),
    getUserUpstreamIdentities: vi.fn(),
    getIdentityMigrationInventory: vi.fn(),
    unlinkUserUpstreamIdentity: vi.fn(),
  },
  applications: {
    listEffectiveAccess: vi.fn(),
    exportEffectiveAccess: vi.fn(),
    previewDelegatedAccess: vi.fn(),
    explainDelegatedAccess: vi.fn(),
    listProtectedResources: vi.fn().mockResolvedValue([]),
    createProtectedResource: vi.fn(),
    configureProtectedResource: vi.fn(),
    listClientResourceGrants: vi.fn().mockResolvedValue([]),
    configureClientResourceGrant: vi.fn(),
    revokeClientResourceGrant: vi.fn(),
    getApplications: vi.fn(),
    getApplication: vi.fn(),
    getApplicationProfilePolicies: vi.fn(),
    createApplication: vi.fn(),
    updateApplicationMetadata: vi.fn(),
    configureApplicationOAuth: vi.fn(),
    disableApplication: vi.fn(),
    enableApplication: vi.fn(),
    deleteApplication: vi.fn(),
    listApplicationCredentials: vi.fn(),
    addApplicationSecret: vi.fn(),
    revokeApplicationCredential: vi.fn(),
  },
  roles: {
    previewImpact: vi.fn(),
    getRoles: vi.fn(),
    getRole: vi.fn(),
    createRole: vi.fn(),
    updateRole: vi.fn(),
    deleteRole: vi.fn(),
    getPlatformPermissionCatalog: vi.fn(),
  },
  groups: {
    getGroups: vi.fn(),
    getGroup: vi.fn(),
    createGroup: vi.fn(),
    updateGroup: vi.fn(),
    deleteGroup: vi.fn(),
    getGroupMembers: vi.fn(),
    addMemberToGroup: vi.fn(),
    removeMemberFromGroup: vi.fn(),
    getGroupMappings: vi.fn(),
    addGroupMapping: vi.fn(),
    removeGroupMapping: vi.fn(),
  },
  sessions: {
    getSessions: vi.fn(),
    getSession: vi.fn(),
    revokeSession: vi.fn(),
  },
  providers: {
    getProviders: vi.fn(),
    getProvider: vi.fn(),
    createProvider: vi.fn(),
    updateProvider: vi.fn(),
    enableProvider: vi.fn(),
    disableProvider: vi.fn(),
    deleteProvider: vi.fn(),
    setEmailVerificationTrust: vi.fn(),
  },
  settings: {
    getMailHistory: vi.fn(),
    retryMail: vi.fn(),
    getMailVersions: vi.fn(),
    getMailVersion: vi.fn(),
    restoreMailVersion: vi.fn(),
    getMailTemplates: vi.fn(),
    previewMailTemplate: vi.fn(),
    saveMailTemplate: vi.fn(),
    testMailTemplate: vi.fn(),
    getEmailSettings: vi.fn(),
    saveEmailSettings: vi.fn(),
    sendTestEmail: vi.fn(),
    getIdentityHealth: vi.fn(),
    getHealthAlerts: vi.fn(),
    acknowledgeHealthAlert: vi.fn(),
    getHealthNotifications: vi.fn(),
    saveHealthNotifications: vi.fn(),
    getAuthenticationSettings: vi.fn(),
    getAuthenticationProviders: vi.fn(),
    setDefaultProvider: vi.fn(),
    setLocalFallback: vi.fn(),
  },
  audit: {
    getAuditActions: vi.fn(),
    getAuditEntries: vi.fn(),
  },
  applicationPermissions: {
    addDelegatedMaintainer: vi.fn(),
    removeDelegatedMaintainer: vi.fn(),
    getPermissionDependencies: vi.fn(),
    transferApplicationOwnership: vi.fn(),
    addApplicationPermission: vi.fn(),
    getRegisteredApplications: vi.fn(),
    getRegisteredApplication: vi.fn(),
    updateRegisteredApplication: vi.fn(),
    getApplicationPermissionHistory: vi.fn(),
    getApplicationPermissionDiagnostics: vi.fn(),
    registerPermissionManifest: vi.fn(),
    importPermissionManifestFromEndpoint: vi.fn(),
    changeApplicationLifecycle: vi.fn(),
  },
  currentUser: {
    getCurrentUser: vi.fn(),
  },
};

export function page<T>(items: T[], overrides: Record<string, unknown> = {}) {
  return { items, totalCount: items.length, page: 1, pageSize: 25, totalPages: 1, ...overrides };
}

export function resetApiMocks() {
  for (const domain of Object.values(mockApi)) {
    for (const fn of Object.values(domain)) {
      (fn as ReturnType<typeof vi.fn>).mockReset();
    }
  }
}

export const apiWithStringError = { api: mockApi, getApiErrorMessage: String };
export const apiWithErrorMessage = {
  api: mockApi,
  getApiErrorMessage: (error: unknown) => (error instanceof Error ? error.message : String(error)),
  isApiError: () => false,
};

export function mockTwoRolePages() {
  const roles = Array.from({ length: 101 }, (_, index) => ({
    id: `role-${index}`, name: `role-${index}`, displayName: `Role ${index}`,
    isSystemRole: false, isActive: true, permissions: [],
  }));
  mockApi.roles.getRoles.mockImplementation(async ({ page: requestedPage }) =>
    page(roles.slice((requestedPage - 1) * 100, requestedPage * 100), {
      page: requestedPage, pageSize: 100, totalCount: 101, totalPages: 2,
    })
  );
}
