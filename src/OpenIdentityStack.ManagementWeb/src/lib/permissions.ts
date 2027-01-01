import { applicationPermissionsRead, applicationsRead, groupsManageMembers, groupsWrite, groupsRead, auditLogsRead, rolesAssign, rolesRead, usersRead } from './generated-permissions';

export const provisioningPermissions = [usersRead, groupsRead, rolesRead, auditLogsRead, applicationPermissionsRead];
export const provisioningApprovalPermissions = [...provisioningPermissions, groupsWrite, groupsManageMembers, rolesAssign];

export const accessRequestPermissions = [usersRead, rolesRead, rolesAssign];
export const reviewPermissions = [usersRead, groupsRead, rolesRead, applicationsRead, applicationPermissionsRead];
export const coordinatorPermissions = [...reviewPermissions, rolesAssign, auditLogsRead];

export {
  allPermissions,
  hasAnyPermission,
  hasEveryPermission,
  hasPermission,
} from '@openidentitystack/admin-api-client';
