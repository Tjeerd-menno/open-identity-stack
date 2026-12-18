import { Box, Button, Card, Center, Loader, Stack, Text, ThemeIcon, Title } from '@mantine/core';
import { lazy, Suspense, type ReactNode } from 'react';
import { Navigate, Outlet, Route, Routes, useLocation } from 'react-router';
import { AppShell } from '@/components/AppShell';
import { Icon } from '@/components/Icon';
import { CenteredState } from '@/components/primitives';
import { useAuth } from '@/lib/auth-context';
import { crudRoutePolicies } from '@/lib/generated-crud-route-policies';
import { systemManageSettings, systemViewMetrics } from '@/lib/generated-permissions';
import { accessRequestPermissions, hasAnyPermission, hasEveryPermission } from '@/lib/permissions';

// Feature pages are lazily loaded so each route ships as its own chunk instead of in the initial bundle.
const AccessRequestsPage = lazy(() => import('@/features/users/AccessRequestsPage'));
const MailTemplatesPage = lazy(() => import('@/features/settings/MailTemplatesPage'));
const MailHistoryPage = lazy(() => import('@/features/settings/MailHistoryPage'));
const EmailSettingsPage = lazy(() => import('@/features/settings/EmailSettingsPage'));
const IdentityHealthPage = lazy(() => import('@/features/health/IdentityHealthPage'));
const OverviewPage = lazy(() => import('@/features/overview/OverviewPage').then((m) => ({ default: m.OverviewPage })));
const UsersPage = lazy(() => import('@/features/users/UsersPage').then((m) => ({ default: m.UsersPage })));
const UserDetailPage = lazy(() => import('@/features/users/UserDetailPage').then((m) => ({ default: m.UserDetailPage })));
const ApplicationsPage = lazy(() => import('@/features/applications/ApplicationsPage').then((m) => ({ default: m.ApplicationsPage })));
const ApplicationDetailPage = lazy(() => import('@/features/applications/ApplicationDetailPage').then((m) => ({ default: m.ApplicationDetailPage })));
const RolesPage = lazy(() => import('@/features/roles/RolesPage').then((m) => ({ default: m.RolesPage })));
const RoleDetailPage = lazy(() => import('@/features/roles/RoleDetailPage').then((m) => ({ default: m.RoleDetailPage })));
const GroupsPage = lazy(() => import('@/features/groups/GroupsPage').then((m) => ({ default: m.GroupsPage })));
const GroupDetailPage = lazy(() => import('@/features/groups/GroupDetailPage').then((m) => ({ default: m.GroupDetailPage })));
const PermissionsPage = lazy(() => import('@/features/permissions/PermissionsPage').then((m) => ({ default: m.PermissionsPage })));
const PermissionsDetailPage = lazy(() => import('@/features/permissions/PermissionsDetailPage').then((m) => ({ default: m.PermissionsDetailPage })));
const SessionsPage = lazy(() => import('@/features/sessions/SessionsPage').then((m) => ({ default: m.SessionsPage })));
const SessionDetailPage = lazy(() => import('@/features/sessions/SessionDetailPage').then((m) => ({ default: m.SessionDetailPage })));
const ProvidersPage = lazy(() => import('@/features/providers/ProvidersPage').then((m) => ({ default: m.ProvidersPage })));
const ProviderDetailPage = lazy(() => import('@/features/providers/ProviderDetailPage').then((m) => ({ default: m.ProviderDetailPage })));
const AuthenticationSettingsPage = lazy(() => import('@/features/providers/AuthenticationSettingsPage').then((m) => ({ default: m.AuthenticationSettingsPage })));
const AuditPage = lazy(() => import('@/features/audit/AuditPage').then((m) => ({ default: m.AuditPage })));

function BrandLockup({ size = 'lg' }: { size?: 'lg' | 'sm' }) {
  const dim = size === 'lg' ? 36 : 30;
  return (
    <ThemeIcon color="blue" radius="md" size={dim} variant="filled">
      <Icon name="shield-check" size={size === 'lg' ? 21 : 18} stroke={2.2} />
    </ThemeIcon>
  );
}

function LoginScreen() {
  const auth = useAuth();
  return (
    <Center mih="100vh" p="md" style={{ background: 'var(--mw-surface-sunken)' }}>
      <Box w={400} maw="100%">
        <Stack align="center" gap="xs" mb="lg">
          <BrandLockup />
          <Text fw={700} size="xl" style={{ letterSpacing: '-0.3px' }}>
            OpenIdentity
            <Text c="blue" component="span" fw={700} inherit>
              Stack
            </Text>
          </Text>
        </Stack>
        <Card padding="xl" shadow="sm">
          <Title order={2}>Sign in</Title>
          <Text c="dimmed" mt={4} mb="lg" size="sm">
            Management Web · operator console
          </Text>
          <Button fullWidth size="md" onClick={() => void auth.login()}>
            Sign in
          </Button>
        </Card>
        <Text c="dimmed" mt="lg" size="xs" ta="center">
          Protected by OpenIdentityStack · OpenID Connect
        </Text>
      </Box>
    </Center>
  );
}

function FullScreenLoader({ label }: { label: string }) {
  return (
    <Center mih="100vh" style={{ background: 'var(--mw-surface-sunken)' }}>
      <Stack align="center" gap="sm">
        <Loader color="blue" size="lg" />
        <Text c="dimmed" size="sm">
          {label}
        </Text>
      </Stack>
    </Center>
  );
}

function PageLoader() {
  return (
    <Center py="xl">
      <Loader color="blue" />
    </Center>
  );
}

// Pathless layout route: keeps the AppShell rendered while a lazily loaded page chunk is fetched.
function LazyPageOutlet() {
  return (
    <Suspense fallback={<PageLoader />}>
      <Outlet />
    </Suspense>
  );
}

function RequirePermissions({ permissions, children, requireAll = false }: { permissions: string[]; children: ReactNode; requireAll?: boolean }) {
  const auth = useAuth();
  if (!(requireAll ? hasEveryPermission : hasAnyPermission)(auth.permissions, permissions)) {
    return (
      <CenteredState
        icon="shield-off"
        iconColor="orange"
        title="Access denied"
        text={`You need ${requireAll ? 'all' : 'one'} of: ${permissions.join(', ')} to view this area.`}
      />
    );
  }
  return <>{children}</>;
}

export function AppRoutes() {
  const auth = useAuth();
  const location = useLocation();

  if (location.pathname === '/auth/callback' || location.pathname === '/auth/silent-callback') {
    return <FullScreenLoader label="Completing sign-in…" />;
  }

  if (auth.isLoading) {
    return <FullScreenLoader label="Loading console…" />;
  }

  if (!auth.isAuthenticated) {
    return <LoginScreen />;
  }

  return (
    <Routes>
      <Route element={<AppShell />}>
        <Route element={<LazyPageOutlet />}>
          <Route index element={<OverviewPage />} />
          <Route path="access-requests" element={
            <RequirePermissions permissions={accessRequestPermissions} requireAll><AccessRequestsPage /></RequirePermissions>
          } />
          <Route path="settings/email/templates" element={
            <RequirePermissions permissions={[systemManageSettings]}><MailTemplatesPage /></RequirePermissions>
          } />
          <Route path="settings/email/history" element={
            <RequirePermissions permissions={[systemManageSettings]}><MailHistoryPage /></RequirePermissions>
          } />
          <Route path="settings/email" element={
            <RequirePermissions permissions={[systemManageSettings]}><EmailSettingsPage /></RequirePermissions>
          } />
          <Route path="identity-health" element={
            <RequirePermissions permissions={[systemViewMetrics]}><IdentityHealthPage /></RequirePermissions>
          } />
          <Route
            path="users"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.users]}>
                <UsersPage />
              </RequirePermissions>
            }
          />
          <Route
            path="users/:userId"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.userDetail]}>
                <UserDetailPage />
              </RequirePermissions>
            }
          />
          <Route
            path="groups"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.groups]}>
                <GroupsPage />
              </RequirePermissions>
            }
          />
          <Route
            path="groups/:groupId"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.groupDetail]}>
                <GroupDetailPage />
              </RequirePermissions>
            }
          />
          <Route
            path="roles"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.roles]}>
                <RolesPage />
              </RequirePermissions>
            }
          />
          <Route
            path="roles/:roleId"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.roleDetail]}>
                <RoleDetailPage />
              </RequirePermissions>
            }
          />
          <Route
            path="application-permissions"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.applicationPermissions]}>
                <PermissionsPage />
              </RequirePermissions>
            }
          />
          <Route
            path="application-permissions/:registrationId"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.applicationPermissionDetail]}>
                <PermissionsDetailPage />
              </RequirePermissions>
            }
          />
          <Route
            path="applications"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.applications]}>
                <ApplicationsPage />
              </RequirePermissions>
            }
          />
          <Route
            path="applications/:applicationId"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.applicationDetail]}>
                <ApplicationDetailPage />
              </RequirePermissions>
            }
          />
          <Route
            path="sessions"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.sessions]}>
                <SessionsPage />
              </RequirePermissions>
            }
          />
          <Route
            path="sessions/:sessionId"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.sessionDetail]}>
                <SessionDetailPage />
              </RequirePermissions>
            }
          />
          <Route
            path="providers"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.providers]}>
                <ProvidersPage />
              </RequirePermissions>
            }
          />
          <Route
            path="providers/settings"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.authenticationSettings]}>
                <AuthenticationSettingsPage />
              </RequirePermissions>
            }
          />
          <Route
            path="providers/:providerId"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.providerDetail]}>
                <ProviderDetailPage />
              </RequirePermissions>
            }
          />
          <Route
            path="audit-entries"
            element={
              <RequirePermissions permissions={[crudRoutePolicies.auditEntries]}>
                <AuditPage />
              </RequirePermissions>
            }
          />
          {/* Preserve the /settings entry point; authentication settings live under providers. */}
          <Route path="settings" element={<Navigate replace to="/providers/settings" />} />
          <Route path="*" element={<Navigate replace to="/" />} />
        </Route>
      </Route>
    </Routes>
  );
}
