import { groupsManageMembers, groupsWrite, groupsRead, auditLogsRead, rolesAssign, rolesRead, usersRead } from './generated-permissions';

export const provisioningPermissions = [usersRead, groupsRead, rolesRead, auditLogsRead];
export const provisioningApprovalPermissions = [...provisioningPermissions, groupsWrite, groupsManageMembers, rolesAssign];

export const accessRequestPermissions = [usersRead, rolesRead, rolesAssign];

export {
  allPermissions,
  hasAnyPermission,
  hasEveryPermission,
  hasPermission,
} from '@openidentitystack/admin-api-client';
