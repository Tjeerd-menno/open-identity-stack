import type { AdminApiClient, PaginatedResponse } from './index';

export type UserStatus = 'PendingVerification' | 'Active' | 'Disabled' | 'Locked';

export type UserListItem = {
  id: string;
  email: string;
  displayName: string;
  status: UserStatus;
  createdAt: string;
};

export type UserProfile = Record<string, unknown>;

export type User = UserListItem & {
  emailVerified?: boolean;
  emailVerificationEvidence?: { email: string; providerId: string | null; issuer: string | null; verifiedAt: string; withdrawnAt: string | null }[];
  mfaEnabled: boolean;
  lastLoginAt: string | null;
  modifiedAt: string | null;
  profile: UserProfile;
};

export type RoleListItem = {
  assignedUntil?: string | null;
  id: string;
  name: string;
  displayName: string;
  isSystemRole: boolean;
  isActive: boolean;
};

export type UserGroup = {
  id: string;
  name: string;
  displayName?: string | null;
  description?: string | null;
  memberCount?: number;
};

export type IdentityMigrationLink = {
  providerId: string;
  providerName: string;
  subjectId: string;
  issuer: string | null;
  associationEvidence: string;
  isQuarantined: boolean;
};

export type IdentityMigrationUser = {
  userId: string;
  displayName: string;
  status: string;
  hasPasswordCredential: boolean;
  candidateFederationProviderIds: string[];
  migrationBlocked: boolean;
  recoveryRequired: boolean;
  identities: IdentityMigrationLink[];
};

export type IdentityMigrationInventory = {
  items: IdentityMigrationUser[];
  totalCount: number;
  page: number;
  pageSize: number;
};

export type UpstreamIdentity = {
  issuer?: string | null;
  associationEvidence?: string;
  isQuarantined?: boolean;
  providerId: string;
  providerName?: string | null;
  subject: string;
  subjectId?: string;
  email?: string | null;
  linkedAt?: string | null;
  lastLoginAt?: string | null;
};

export type UserListParams = {
  page?: number;
  pageSize?: number;
  search?: string;
};

export type CreateUserRequest = {
  email: string;
  displayName: string;
  password: string;
  profile?: Record<string, unknown>;
};

export type UserAddressRequest = {
  formatted?: string | null;
  streetAddress?: string | null;
  locality?: string | null;
  region?: string | null;
  postalCode?: string | null;
  country?: string | null;
};

export type UserProfileRequest = {
  givenName?: string | null;
  familyName?: string | null;
  middleName?: string | null;
  nickname?: string | null;
  preferredUsername?: string | null;
  profile?: string | null;
  picture?: string | null;
  website?: string | null;
  gender?: string | null;
  birthdate?: string | null;
  zoneInfo?: string | null;
  locale?: string | null;
  /** A supplied address replaces the entire address. */
  address?: UserAddressRequest | null;
  phoneNumber?: string | null;
  phoneNumberVerified?: false | null;
};

export type UpdateUserRequest = {
  displayName?: string | null;
  /** Supplying a profile object clears phone verification, even if the number is unchanged. */
  profile?: UserProfileRequest | null;
};

export type UpdateUserResponse = {
  userId: string;
  updatedAt: string;
};

export type DisableUserRequest = {
  reason: string;
};

export type ResetPasswordRequest = {
  newPassword: string;
};

export type UserStatusChangeResponse = {
  userId: string;
  status?: UserStatus;
  timestamp?: string;
};

export type PasswordResetResponse = {
  userId: string;
  resetAt: string;
};

export type AccessRequest = {
  id: string;
  userId: string;
  email: string;
  roleId: string;
  role: string;
  durationMinutes: number;
  justification: string;
  requestedAt: string;
  isOwn: boolean;
};

export type OnboardingStatus = { id: string; displayName: string; state: string; expiresAt: string | null };

type GrantLabels = { role: string; user: string };

function grantTarget(userId: string, roleId: string, labels?: GrantLabels) {
  return labels ? `Grant ${labels.role} (${roleId}) to ${labels.user} (${userId})` : `Grant role ${roleId} to user ${userId}`;
}

export type UsersContract = {
  inviteUser: (data: Pick<CreateUserRequest, 'email' | 'displayName'>) => Promise<OnboardingStatus>;
  getOnboarding: (userId: string) => Promise<OnboardingStatus>;
  updateInvitation: (userId: string, operation: 'cancel' | 'resend') => Promise<void>;
  requirePasswordChange: (userId: string) => Promise<void>;
  getAccessRequests: () => Promise<AccessRequest[]>;
  reviewAccessRequest: (id: string, decision: 'approve' | 'deny',
    request?: Pick<AccessRequest, 'email' | 'role' | 'durationMinutes'> & Partial<Pick<AccessRequest, 'roleId' | 'justification'>>) => Promise<void>;
  getUsers: (params?: UserListParams) => Promise<PaginatedResponse<UserListItem>>;
  getUser: (userId: string) => Promise<User>;
  createUser: (data: CreateUserRequest) => Promise<User>;
  updateUser: (userId: string, data: UpdateUserRequest) => Promise<UpdateUserResponse>;
  disableUser: (userId: string, data: DisableUserRequest) => Promise<UserStatusChangeResponse>;
  enableUser: (userId: string) => Promise<UserStatusChangeResponse>;
  deleteUser: (userId: string) => Promise<void>;
  resetUserPassword: (userId: string, data: ResetPasswordRequest) => Promise<PasswordResetResponse>;
  getUserRoles: (userId: string) => Promise<RoleListItem[]>;
  assignTemporaryRole: (userId: string, roleId: string, durationMinutes: number, reason: string, labels?: GrantLabels) => Promise<void>;
  assignUserRole: (userId: string, roleId: string, labels?: GrantLabels) => Promise<void>;
  unassignUserRole: (userId: string, roleId: string) => Promise<void>;
  getUserGroups: (userId: string) => Promise<UserGroup[]>;
  getIdentityMigrationInventory: (params: { providerId?: string; page?: number; pageSize?: number }) => Promise<IdentityMigrationInventory>;
  getUserUpstreamIdentities: (userId: string) => Promise<UpstreamIdentity[]>;
  unlinkUserUpstreamIdentity: (userId: string, providerId: string) => Promise<void>;
};

function normalizeUpstreamIdentityListResponse(response: { items?: UpstreamIdentity[] } | UpstreamIdentity[]): UpstreamIdentity[] {
  return Array.isArray(response) ? response : (response.items ?? []);
}

function normalizeUserRolesResponse(response: { userId?: string; roles?: RoleListItem[] } | RoleListItem[]): RoleListItem[] {
  return Array.isArray(response) ? response : (response.roles ?? []);
}

export function createUsersContract(client: AdminApiClient): UsersContract {
  return {
    inviteUser: (data) => client.post<OnboardingStatus>('/api/admin/users/invitations', data),
    getOnboarding: (id) => client.get<OnboardingStatus>(`/api/admin/users/${id}/onboarding`),
    updateInvitation: (id, operation) => client.post<void>(`/api/admin/users/${id}/invitations/${operation}`, undefined, undefined,
      operation === 'cancel'
        ? { action: 'Cancel invitation', effect: `Withdraw the pending invitation for user ${id}. Their invitation link will stop working.` }
        : { action: 'Resend invitation', effect: `Send a new invitation email to user ${id}.` }),
    requirePasswordChange: (id) => client.post<void>(`/api/admin/users/${id}/require-password-change`, undefined, undefined,
      { action: 'Require password change', effect: `Sign user ${id} out of all sessions and require a new password at their next sign-in.` }),
    getUsers: (params?: UserListParams) => client.get<PaginatedResponse<UserListItem>>('/api/admin/users', params),
    getUser: (userId) => client.get<User>(`/api/admin/users/${userId}`),
    createUser: (data) => client.post<User>('/api/admin/users', data),
    updateUser: (userId, data) => client.put<UpdateUserResponse>(`/api/admin/users/${userId}`, data),
    disableUser: (userId, data) => client.post<UserStatusChangeResponse>(`/api/admin/users/${userId}/disable`, data),
    enableUser: (userId) => client.post<UserStatusChangeResponse>(`/api/admin/users/${userId}/enable`, undefined, undefined,
      { action: 'Enable user', effect: `Restore sign-in for user ${userId} with their existing access.` }),
    deleteUser: (userId) => client.delete<void>(`/api/admin/users/${userId}`),
    resetUserPassword: (userId, data) => client.post<PasswordResetResponse>(`/api/admin/users/${userId}/reset-password`, data, undefined,
      { action: 'Reset password', effect: `Replace the password for user ${userId}. Their current password will stop working.` }),
    getUserRoles: async (userId) => {
      const response = await client.get<{ userId: string; roles: RoleListItem[] }>(
        `/api/admin/users/${userId}/roles`
      );
      return normalizeUserRolesResponse(response);
    },
    getAccessRequests: () => client.get<AccessRequest[]>('/api/admin/access-requests'),
    reviewAccessRequest: (id, decision, request) => client.post<void>(`/api/admin/access-requests/${id}/${decision}`, undefined, undefined, {
      action: decision === 'approve' ? 'Grant temporary access' : 'Deny access',
      effect: request ? `${request.email} requested ${request.role} for ${request.durationMinutes} minutes.` : `Access request ${id}`,
      accessRequest: {
        id, decision, roleId: request?.roleId, justification: request?.justification,
        consequence: decision === 'approve' ? 'access starts on approval and expires automatically.'
          : 'this request will close without granting access.',
      },
    }),
    assignTemporaryRole: (userId, roleId, durationMinutes, reason, labels) =>
      client.post<void>(`/api/admin/users/${userId}/roles/${roleId}/temporary`, { durationMinutes, reason }, undefined,
        { action: 'Grant temporary access', effect: `${grantTarget(userId, roleId, labels)}. Access expires ${durationMinutes} minutes after approval.` }),
    assignUserRole: (userId, roleId, labels) => client.post<void>(`/api/admin/users/${userId}/roles/${roleId}`, undefined, undefined,
      { action: 'Assign permanent role', effect: `${grantTarget(userId, roleId, labels)} with no expiry.` }),
    unassignUserRole: (userId, roleId) => client.delete<void>(`/api/admin/users/${userId}/roles/${roleId}`),
    getUserGroups: (userId) => client.get<UserGroup[]>(`/api/admin/users/${userId}/groups`),
    getIdentityMigrationInventory: (params) => client.get<IdentityMigrationInventory>("/api/admin/users/identity-migration-inventory", params),
    getUserUpstreamIdentities: async (userId) => {
      const response = await client.get<{ items: UpstreamIdentity[] }>(`/api/admin/users/${userId}/upstream-identities`);
      return normalizeUpstreamIdentityListResponse(response);
    },
    unlinkUserUpstreamIdentity: (userId, providerId) =>
      client.delete<void>(`/api/admin/users/${userId}/upstream-identities/${providerId}`),
  };
}
