// PR #728 shape: single-permission screens that bypass crudRoutePolicies.
import { crudRoutePolicies } from '@/lib/generated-crud-route-policies';
import { accessRequestsApprove, accessRequestsRead, systemManageSettings, systemViewMetrics } from '@/lib/generated-permissions';
import { accessRequestPermissions } from '@/lib/permissions';

export const handCodedRoutes = (
  <>
    <Route path="access-requests" element={
      <RequirePermissions permissions={[accessRequestsRead, accessRequestsApprove]} requireAll><AccessRequestsPage /></RequirePermissions>
    } />
    <Route path="settings/email" element={
      <RequirePermissions permissions={[systemManageSettings]}><EmailSettingsPage /></RequirePermissions>
    } />
    <Route path="identity-health" element={
      <RequirePermissions permissions={[systemViewMetrics]}><IdentityHealthPage /></RequirePermissions>
    } />
    <Route path="users" element={
      <RequirePermissions permissions={[crudRoutePolicies.users]}><UsersPage /></RequirePermissions>
    } />
  </>
);

export const handCodedNav = [
  { label: 'Users', to: '/users', icon: 'users', match: ['/users'], permissions: [crudRoutePolicies.users] },
  { label: 'Access requests', to: '/access-requests', icon: 'list-checks', match: ['/access-requests'], permissions: accessRequestPermissions, requireAll: true },
  { label: 'Email notifications', to: '/settings/email', icon: 'settings', match: ['/settings/email'], permissions: [systemManageSettings] },
  { label: 'Identity Health Center', to: '/identity-health', icon: 'shield-check', match: ['/identity-health'], permissions: [systemViewMetrics] },
];
