import type { AdminApiClient, PaginatedResponse } from './index';

export type Role = {
  id: string;
  name: string;
  displayName: string;
  isSystemRole: boolean;
  isActive: boolean;
  permissions: string[];
  description?: string | null;
};

export type RoleListItem = Role;

export type RoleListParams = {
  page?: number;
  pageSize?: number;
  search?: string;
};

export type RoleListResponse = PaginatedResponse<RoleListItem>;

export type CreateRoleRequest = {
  name: string;
  displayName: string;
  description?: string | null;
  permissions: string[];
  acknowledgeWildcardGrant: boolean;
};

export type UpdateRoleRequest = {
  displayName: string;
  description?: string | null;
  permissions: string[];
  acknowledgeWildcardGrant: boolean;
};

export type PlatformPermissionCatalogItem = {
  permission: string;
  resource: string;
  action: string;
  kind: 'concrete' | 'wildcard';
  displayName: string;
  assignable: boolean;
};

export type PlatformPermissionCatalogResponse = {
  items: PlatformPermissionCatalogItem[];
};

export type ImpactChange = 'add-permission' | 'remove-permission' | 'add-mapping' | 'remove-mapping';
export type ChangeImpact = {
  notice?: string | null;
  totalCount: number;
  users: { id: string; displayName: string; email: string; permissions: string[] }[];
};

export type RolesContract = {
  previewImpact: (subjectId: string, change: ImpactChange, target: string, page: number) => Promise<ChangeImpact>;
  getRoles: (params?: RoleListParams) => Promise<RoleListResponse>;
  getRole: (roleId: string) => Promise<Role>;
  createRole: (data: CreateRoleRequest) => Promise<Role>;
  updateRole: (roleId: string, data: UpdateRoleRequest) => Promise<Role>;
  deleteRole: (roleId: string) => Promise<void>;
  getPlatformPermissionCatalog: () => Promise<PlatformPermissionCatalogResponse>;
};

export function createRolesContract(client: AdminApiClient): RolesContract {
  return {
    previewImpact: (subjectId, change, target, page) => client.get<ChangeImpact>(`/api/admin/roles/${subjectId}/change-impact`, { change, target, page }),
    getRoles: (params) => client.get<RoleListResponse>('/api/admin/roles', params),
    getRole: (roleId) => client.get<Role>(`/api/admin/roles/${roleId}`),
    createRole: (data) => client.post<Role>('/api/admin/roles', data, undefined,
      { action: 'Create role', effect: `Create ${data.name} with permissions ${data.permissions.join(', ') || 'None'}.` }),
    updateRole: (roleId, data) => client.put<Role>(`/api/admin/roles/${roleId}`, data,
      { action: 'Update role', effect: `Set permissions for ${data.displayName} (${roleId}) to ${data.permissions.join(', ') || 'None'}. This changes access for members.` }),
    deleteRole: (roleId) => client.delete<void>(`/api/admin/roles/${roleId}`),
    getPlatformPermissionCatalog: () => client.get<PlatformPermissionCatalogResponse>('/api/admin/permissions/platform'),
  };
}
