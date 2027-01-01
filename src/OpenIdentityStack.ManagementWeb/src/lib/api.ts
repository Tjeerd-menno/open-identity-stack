import {
  createAdminApiClient,
  createAdministrativeAccessContract,
  createApplicationPermissionsContract,
  createApplicationsContract,
  createAuditEntriesContract,
  createCurrentUserContract,
  createGroupsContract,
  createProvidersContract,
  createRolesContract,
  createSessionsContract,
  createSettingsContract,
  createUsersContract,
  formatApiError,
  type AdminApiClientOptions,
} from '@openidentitystack/admin-api-client';
import { getApiBaseUrl } from './runtime-config';
import { accessReviews } from './access-reviews';

export type { ApiError, PaginatedResponse } from '@openidentitystack/admin-api-client';
export const getApiErrorMessage = formatApiError;

let accessTokenProvider: (() => Promise<string | null>) | null = null;
let unauthorizedHandler: (() => void) | null = null;
type ApprovalHandler = NonNullable<AdminApiClientOptions['onAdministrativeApprovalRequired']>;
let administrativeApprovalHandler: ApprovalHandler | null = null;

export function setAdministrativeApprovalHandler(handler: ApprovalHandler | null): void {
  administrativeApprovalHandler = handler;
}

export function setAccessTokenProvider(provider: () => Promise<string | null>): void {
  accessTokenProvider = provider;
}

export function setUnauthorizedHandler(handler: (() => void) | null): void {
  unauthorizedHandler = handler;
}

const client = createAdminApiClient({
  baseUrl: getApiBaseUrl,
  getAccessToken: () => (accessTokenProvider ? accessTokenProvider() : Promise.resolve(null)),
  onUnauthorized: () => unauthorizedHandler?.(),
  onAdministrativeApprovalRequired: (error, summary) => administrativeApprovalHandler?.(error, summary) ?? Promise.resolve(false),
});

type DirectoryInventory = {
  groups: { id: string; source: string; externalId: string; displayName: string; localGroupId: string | null; revision: number }[];
  targets: { id: string; name: string }[];
  sources: string[];
};
type DirectoryHistory = {
  lastSuccess: string | null;
  events: { id: string; timestamp: string; status: number; reason: string; operation: string; correlationId: string }[];
};
type MappingPreview = {
  revision: string;
  conflict: string | null;
  permissions: string[];
  changes: { userId: string; addGroup: string | null; removeGroup: string | null; added: string[]; removed: string[]; retained: string[] }[];
};

/** Typed access to every Admin API domain, backed by the shared client. */
export const api = {
  reviews: accessReviews(client),
  provisioning: {
    inventory: () => client.get<DirectoryInventory>('/api/admin/provisioning'),
    history: (source: string, correlation: string) => client.get<DirectoryHistory>('/api/admin/provisioning/history', { source, correlation }),
    preview: (id: string, localGroupId: string | null) =>
      client.post<MappingPreview>(`/api/admin/provisioning/${id}/preview`, { localGroupId }),
    apply: (id: string, localGroupId: string | null, revision: string) =>
      client.post<MappingPreview>(`/api/admin/provisioning/${id}/apply`, { localGroupId, revision }, undefined,
        { action: 'Apply group mapping', effect: localGroupId ? `Map directory group ${id} to local group ${localGroupId}.` : `Withdraw the mapping for directory group ${id}.` }),
  },
  administrativeAccess: createAdministrativeAccessContract(client),
  users: createUsersContract(client),
  groups: createGroupsContract(client),
  applications: createApplicationsContract(client),
  roles: createRolesContract(client),
  sessions: createSessionsContract(client),
  providers: createProvidersContract(client),
  settings: createSettingsContract(client),
  audit: createAuditEntriesContract(client),
  applicationPermissions: createApplicationPermissionsContract(client),
  currentUser: createCurrentUserContract(client),
};
