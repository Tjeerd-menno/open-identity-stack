import type { IconName } from '@/components/Icon';
import { crudRoutePolicies } from './generated-crud-route-policies';
import { provisioningPermissions, accessRequestPermissions, reviewPermissions, hasAnyPermission, hasEveryPermission } from './permissions';

export type NavItem = {
  label: string;
  to: string;
  icon: IconName;
  permissions?: string[];
  requireAll?: boolean;
};

export const NAV: Record<string, NavItem[]> = {
  '': [
    { label: 'Overview', to: '/', icon: 'layout-dashboard' },
  ],
  'People and access': [
    { label: 'Users', to: '/users', icon: 'users', permissions: [crudRoutePolicies.users] },
    { label: 'Access requests', to: '/access-requests', icon: 'list-checks', permissions: accessRequestPermissions, requireAll: true },
    { label: 'Access reviews', to: '/access-reviews', icon: 'list-checks', permissions: reviewPermissions, requireAll: true },
    { label: 'Groups', to: '/groups', icon: 'users-round', permissions: [crudRoutePolicies.groups] },
    { label: 'Roles', to: '/roles', icon: 'shield', permissions: [crudRoutePolicies.roles] },
  ],
  'Integrations': [
    { label: 'Applications', to: '/applications', icon: 'app-window', permissions: [crudRoutePolicies.applications] },
    {
      label: 'Application permissions',
      to: '/application-permissions',
      icon: 'list-checks',
      permissions: [crudRoutePolicies.applicationPermissions],
    },
    { label: 'Identity providers', to: '/providers', icon: 'globe', permissions: [crudRoutePolicies.providers] },
    { label: 'Provisioning', to: '/provisioning', icon: 'globe', permissions: provisioningPermissions, requireAll: true },
  ],
  'Operations': [
    { label: 'Sessions', to: '/sessions', icon: 'activity', permissions: [crudRoutePolicies.sessions] },
    { label: 'Identity Health Center', to: '/identity-health', icon: 'shield-check', permissions: [crudRoutePolicies.identityHealth] },
    { label: 'Audit', to: '/audit-entries', icon: 'scroll-text', permissions: [crudRoutePolicies.auditEntries] },
  ],
  'Settings': [
    {
      label: 'Authentication settings',
      to: '/providers/settings',
      icon: 'settings',
      permissions: [crudRoutePolicies.authenticationSettings],
    },
    { label: 'Email notifications', to: '/settings/email', icon: 'settings', permissions: [crudRoutePolicies.emailSettings] },
  ],
};

export function visibleNavigation(permissions: string[]) {
  return Object.entries(NAV).map(([section, items]) => ({
    section,
    links: items.filter(item => !item.permissions ||
      (item.requireAll ? hasEveryPermission : hasAnyPermission)(permissions, item.permissions)),
  })).filter(group => group.links.length);
}
