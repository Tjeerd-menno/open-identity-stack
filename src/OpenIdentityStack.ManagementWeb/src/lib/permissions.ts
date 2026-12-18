import { rolesAssign, rolesRead, usersRead } from './generated-permissions';

export const accessRequestPermissions = [usersRead, rolesRead, rolesAssign];

export {
  allPermissions,
  hasAnyPermission,
  hasEveryPermission,
  hasPermission,
} from '@openidentitystack/admin-api-client';
