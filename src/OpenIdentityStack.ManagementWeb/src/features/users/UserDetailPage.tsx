import { ApprovalFreshness } from '@/components/ApprovalFreshness';
import { useApprovalWindow } from '@/components/approval-context';
import { OnboardingActions } from './OnboardingActions';
import { DisableUserModal } from './DisableUserModal';
import { DetailPlaceholder, FieldPlaceholder, RowPlaceholders } from '@/components/Loading';
import { Modal } from '@/components/Modal';
import { SectionTabs } from '@/components/SectionTabs';
import { ConfirmModal } from '@/components/ConfirmModal';
import { ActionIcon, Alert, Anchor, Box, Button, Group, PasswordInput, Select, Skeleton, Stack, Tabs, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient, type UseQueryResult } from '@tanstack/react-query';
import { useEffect, useMemo, useRef, useState } from 'react';
import { Link, useLocation, useParams, useSearchParams } from 'react-router';
import type { UpstreamIdentity, User, UserGroup, UserRoleListItem } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { BackLink, DetailError, DetailHeader, ErrorState, FieldRow, SectionCard, StatusBadge } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import {
  all,
  groupsRead,
  providersRead,
  rolesAssign,
  rolesRead,
  systemViewMetrics,
  usersDisable,
  usersResetPassword,
  usersWrite,
} from '@/lib/generated-permissions';
import { accessRequestPermissions, hasEveryPermission, hasPermission } from '@/lib/permissions';
import { formatDateTime, formatRelativeTime } from '@/lib/format';
import { useSyncedForm } from '@/lib/use-synced-form';
import { FormConflict } from '@/components/FormConflict';
import { UnsavedChanges, UnsavedChangesGroup } from '@/components/UnsavedChanges';
import { getAllRoles, roleLabel } from '@/lib/roles';
import { PermissionList } from '@/features/roles/PermissionList';

export function UserDetailPage() {
  const { userId = '' } = useParams();
  const auth = useAuth();
  const { state } = useLocation();
  const back = state?.directory?.fromAccessRequests && hasEveryPermission(auth.permissions, accessRequestPermissions)
    ? { label: 'Back to access requests', to: '/access-requests' }
    : state?.directory?.fromHealth && hasPermission(auth.permissions, systemViewMetrics)
      ? { label: 'Back to health report', to: '/identity-health' }
      : { label: 'Back to users', to: '/users' };
  const queryClient = useQueryClient();
  // Gate each action on the granular permission its backend endpoint actually requires,
  // rather than treating users:write as an umbrella (UsersApi authorizes disable, reset,
  // role assignment and group/role reads independently).
  const canWrite = hasPermission(auth.permissions, usersWrite);
  const canResetPassword = hasPermission(auth.permissions, usersResetPassword);
  const canDisableUser = hasPermission(auth.permissions, usersDisable);
  const canReadRoles = hasPermission(auth.permissions, rolesRead);
  const canReadGroups = hasPermission(auth.permissions, groupsRead);
  // Assignment is authorized with roles:assign; listing the roles to pick from needs roles:read.
  const canAssignRoles = hasPermission(auth.permissions, rolesAssign);
  const [resetOpened, resetControls] = useDisclosure(false);

  const userQuery = useQuery({ queryKey: ['user', userId], queryFn: () => api.users.getUser(userId) });
  const rolesQuery = useQuery({
    queryKey: ['user', userId, 'roles'],
    queryFn: () => api.users.getUserRoles(userId),
    refetchInterval: (query) => {
      const expiry = Math.min(...(query.state.data ?? []).map(role => role.assignedUntil ? Date.parse(role.assignedUntil) : Infinity));
      return Number.isFinite(expiry) ? Math.min(2_147_483_647, Math.max(1000, expiry - Date.now() + 500)) : false;
    },
    enabled: canReadRoles,
  });
  const groupsQuery = useQuery({
    queryKey: ['user', userId, 'groups'],
    queryFn: () => api.users.getUserGroups(userId),
    enabled: canReadGroups,
  });
  const identitiesQuery = useQuery({
    queryKey: ['user', userId, 'identities'],
    queryFn: () => api.users.getUserUpstreamIdentities(userId),
  });

  const invalidateRoles = () => {
    void queryClient.invalidateQueries({ queryKey: ['identity-health'] });
    return queryClient.invalidateQueries({ queryKey: ['user', userId, 'roles'] });
  };

  const [lastGrant, setLastGrant] = useState<{ userId: string; roleId: string; roleName: string; temporary: boolean } | null>(null);
  const assignRole = useMutation({
    mutationFn: ({ roleId, roleName, minutes, reason }: { roleId: string; roleName: string; minutes: number; reason: string }) => {
      const labels = { role: roleName, user: `${user.displayName} (${user.email})` };
      return minutes ? api.users.assignTemporaryRole(userId, roleId, minutes, reason, labels) : api.users.assignUserRole(userId, roleId, labels);
    },
    onMutate: () => setLastGrant(null),
    onSuccess: async (_, { roleId, roleName, minutes }) => {
      await invalidateRoles();
      setLastGrant({ userId, roleId, roleName, temporary: minutes > 0 });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const unassignRole = useMutation({
    mutationFn: (roleId: string) => api.users.unassignUserRole(userId, roleId),
    onSuccess: (_, roleId) => {
      notifications.show({ message: 'Role removed', color: 'green' });
      setLastGrant(grant => grant?.roleId === roleId ? null : grant);
      return invalidateRoles();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const invalidateIdentities = () => void queryClient.invalidateQueries({ queryKey: ['user', userId, 'identities'] });

  const unlinkIdentity = useMutation({
    mutationFn: (providerId: string) => api.users.unlinkUserUpstreamIdentity(userId, providerId),
    onSuccess: () => {
      notifications.show({ message: 'Identity unlinked', color: 'green' });
      invalidateIdentities();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const enable = useMutation({
    mutationFn: () => api.users.enableUser(userId),
    onSuccess: () => {
      notifications.show({ message: 'User status updated', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['user', userId] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  if (userQuery.isLoading) {
    return <DetailPlaceholder title="Profile" meta={0} tabs={2 + Number(canReadRoles) + Number(canReadGroups)} rows={6} avatar>
      <FieldPlaceholder />
      {canWrite && <Group justify="flex-end" my="md"><Skeleton width={120} height={36} /></Group>}
    </DetailPlaceholder>;
  }
  if (userQuery.isError || !userQuery.data) {
    return <DetailError title="User details" back={back.label} to={back.to}
      message={getApiErrorMessage(userQuery.error)} onRetry={() => void userQuery.refetch()} />;
  }

  const user = userQuery.data;

  return (
    <UserDetailView
      key={user.id}
      back={back}
      user={user}
      userId={userId}
      canWrite={canWrite}
      canResetPassword={canResetPassword}
      canDisableUser={canDisableUser}
      canReadRoles={canReadRoles}
      canReadGroups={canReadGroups}
      canAssignRoles={canAssignRoles}
      rolesQuery={rolesQuery}
      lastGrant={lastGrant?.userId === userId ? lastGrant : null}
      groupsQuery={groupsQuery}
      identitiesQuery={identitiesQuery}
      isAssigningRole={assignRole.isPending}
      onAssignRole={(roleId, roleName, minutes, reason, onSuccess) => assignRole.mutate({ roleId, roleName, minutes, reason }, { onSuccess })}
      pendingRoleId={unassignRole.isPending ? unassignRole.variables : undefined}
      onUnassignRole={(roleId, onSuccess) => unassignRole.mutate(roleId, { onSuccess })}
      isUnlinkingIdentity={unlinkIdentity.isPending}
      unlinkingProviderId={unlinkIdentity.isPending ? unlinkIdentity.variables : undefined}
      onUnlinkIdentity={(providerId, onSuccess) => unlinkIdentity.mutate(providerId, { onSuccess })}
      isTogglingStatus={enable.isPending}
      onToggleStatus={() => enable.mutate()}
      resetOpened={resetOpened}
      onOpenReset={resetControls.open}
      onCloseReset={resetControls.close}
    />
  );
}

type UserDetailViewProps = {
  back: { label: string; to: string };
  user: User;
  userId: string;
  canWrite: boolean;
  canResetPassword: boolean;
  canDisableUser: boolean;
  canReadRoles: boolean;
  canReadGroups: boolean;
  canAssignRoles: boolean;
  rolesQuery: UseQueryResult<UserRoleListItem[]>;
  lastGrant: { roleId: string; roleName: string; temporary: boolean } | null;
  groupsQuery: UseQueryResult<UserGroup[]>;
  identitiesQuery: UseQueryResult<UpstreamIdentity[]>;
  isAssigningRole: boolean;
  onAssignRole: (roleId: string, roleName: string, minutes: number, reason: string, onSuccess: () => void) => void;
  pendingRoleId: string | undefined;
  onUnassignRole: (roleId: string, onSuccess: () => void) => void;
  isUnlinkingIdentity: boolean;
  unlinkingProviderId: string | undefined;
  onUnlinkIdentity: (providerId: string, onSuccess: () => void) => void;
  isTogglingStatus: boolean;
  onToggleStatus: () => void;
  resetOpened: boolean;
  onOpenReset: () => void;
  onCloseReset: () => void;
};

function UserDetailView(props: UserDetailViewProps) {
  const { user } = props;
  const [params] = useSearchParams();
  const requested = params.get('tab');
  const allowed = requested === 'identities' || (requested === 'roles' && props.canReadRoles) || (requested === 'groups' && props.canReadGroups);
  const activeTab = allowed ? requested : 'profile';
  const missing = !allowed && (requested === 'roles' ? rolesRead : requested === 'groups' ? groupsRead : null);

  return (
    <div>
      <BackLink {...props.back} />
      {missing && <Alert color="orange" mb="md" title={requested === 'roles' ? 'Roles unavailable' : 'Groups unavailable'}>
        Showing the profile instead. Ask an administrator for {missing} to view this section.
      </Alert>}
      <DetailHeader
        avatarName={user.displayName}
        title={user.displayName}
        description={user.email}
        badge={<StatusBadge status={user.status} />}
      />
      <UnsavedChangesGroup>
        <UserDetailTabs {...props} activeTab={activeTab} />
      </UnsavedChangesGroup>
      {props.resetOpened && <ResetPasswordModal userId={props.userId} userName={user.displayName} onClose={props.onCloseReset} />}
    </div>
  );
}

function AccountActions({
  user,
  canResetPassword,
  canWrite,
  canDisableUser,
  isTogglingStatus,
  onOpenReset,
  onToggleStatus,
}: UserDetailViewProps) {
  const [confirmDisable, controls] = useDisclosure(false);
  const canToggleStatus = user.status === 'Disabled' ? canWrite : canDisableUser;
  if (!canResetPassword && !canToggleStatus && !canWrite) return <OnboardingActions user={user} />;

  return (
    <Box component="details" mb="sm">
      <Box component="summary" py="sm" mih={44} fw={600} fz="sm" style={{ cursor: 'pointer' }}>Account actions</Box>
      <Group gap="xs">
        {canResetPassword && <Button variant="default" mih={44} leftSection={<Icon name="key-round" size={16} />} onClick={onOpenReset}>Reset password</Button>}
        {canToggleStatus && (user.status === 'Disabled'
          ? <Button variant="default" mih={44} loading={isTogglingStatus} leftSection={<Icon name="power" size={16} />}
              onClick={onToggleStatus}>Enable user</Button>
          : <Button variant="outline" color="red" ml={canResetPassword ? { base: 0, sm: 'sm' } : undefined}
              mih={44} loading={isTogglingStatus} leftSection={<Icon name="ban" size={16} />}
              onClick={controls.open}>Disable user</Button>)}
      </Group>
      <OnboardingActions user={user} />
      {canToggleStatus && user.status !== 'Disabled' && confirmDisable && <DisableUserModal user={user} onClose={controls.close} />}
    </Box>
  );
}

function UserDetailTabs(props: UserDetailViewProps & { activeTab: string }) {
  const { user, canWrite, canReadRoles, canReadGroups, rolesQuery, groupsQuery, identitiesQuery, activeTab } = props;
  const [, setParams] = useSearchParams();
  const { state } = useLocation();
  const count = (query: UseQueryResult<unknown[]>) => query.isError ? 'unavailable' : query.data?.length ?? '…';
  const panelState = (query: UseQueryResult<unknown[]>, label: string) => {
    if (query.isError) return <ErrorState title={`${label} unavailable`} message={getApiErrorMessage(query.error)} onRetry={() => void query.refetch()} />;
    return query.isPending ? <RowPlaceholders rows={3} columns={2} height={36} /> : null;
  };

  return (
    <SectionTabs value={activeTab} label="User section"
      onChange={tab => setParams(tab === 'profile' ? {} : { tab }, { replace: true, state })}
      sections={[
        { value: 'profile', label: 'Profile' },
        ...(canReadRoles ? [{ value: 'roles', label: `Roles (${count(rolesQuery)})` }] : []),
        ...(canReadGroups ? [{ value: 'groups', label: `Groups (${count(groupsQuery)})` }] : []),
        { value: 'identities', label: `Upstream identities (${count(identitiesQuery)})` },
      ]}>
      <AccountActions {...props} />
      <Tabs.Panel value="profile" keepMounted><ProfileCard user={user} canWrite={canWrite} /></Tabs.Panel>
      {canReadRoles && <Tabs.Panel value="roles" keepMounted>
        {props.lastGrant && <GrantReceipt grant={props.lastGrant} user={user} rolesQuery={rolesQuery} />}
        {panelState(rolesQuery, 'Roles') ?? <UserRolesPanel {...props} active={activeTab === 'roles'} />}
      </Tabs.Panel>}
      {canReadGroups && <Tabs.Panel value="groups">{panelState(groupsQuery, 'Groups') ?? <UserGroupsPanel groups={groupsQuery.data ?? []} />}</Tabs.Panel>}
      <Tabs.Panel value="identities">{panelState(identitiesQuery, 'Upstream identities') ?? <UserIdentitiesPanel {...props} />}</Tabs.Panel>
    </SectionTabs>
  );
}

// Stop confirming access at its deadline, even if refreshing the role list takes longer.
function useGrantActive(deadline: number) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    if (!Number.isFinite(deadline) || deadline <= now) return;
    const timer = setTimeout(() => setNow(Date.now()), Math.min(2_147_483_647, deadline - Date.now()));
    return () => clearTimeout(timer);
  }, [deadline, now]);
  return deadline > now;
}

function GrantReceipt({ grant, user, rolesQuery }: Pick<UserDetailViewProps, 'user' | 'rolesQuery'> & {
  grant: NonNullable<UserDetailViewProps['lastGrant']>;
}) {
  const assigned = rolesQuery.data?.find(role => role.id === grant.roleId);
  const expiry = assigned?.assignedUntil;
  const active = useGrantActive(Date.parse(expiry ?? ''));
  const verified = !rolesQuery.isError && assigned && (grant.temporary ? active : !expiry);
  return <Alert mb="sm" role={verified ? 'status' : 'alert'} color={verified ? 'green' : 'orange'} style={{ overflowWrap: 'anywhere' }}>
    <Text size="sm" fw={600}>{verified ? 'Role assigned' : 'Grant saved'} · {assigned ? roleLabel(assigned) : grant.roleName} for <bdi>{user.displayName}</bdi> (<bdi>{user.email}</bdi>)</Text>
    {verified ? expiry ? `Expires ${formatDateTime(expiry)}` : 'Permanent access'
      : grant.temporary ? 'Could not verify the expiry. Check assigned roles before granting again.'
      : 'Could not verify permanent access. Check assigned roles before granting again.'}
    {!verified && !rolesQuery.isError && <Group mt="xs"><Button variant="default" mih={44} loading={rolesQuery.isFetching}
      onClick={() => void rolesQuery.refetch()}>Check assigned roles</Button></Group>}
  </Alert>;
}

function UserRolesPanel({
  active,
  user,
  canReadRoles,
  canAssignRoles,
  rolesQuery,
  isAssigningRole,
  onAssignRole,
  pendingRoleId,
  onUnassignRole,
}: UserDetailViewProps & { active: boolean }) {
  const roles = rolesQuery.data;
  const { alertRoleId, alertRole, alertTarget, matches } = useRoleAlert(active, roles);
  const [removingId, setRemovingId] = useState<string | null>(null);
  const removing = roles?.find(role => role.id === removingId);

  return (
    <SectionCard
      title="Assigned roles"
    >
      {alertRoleId && !matches && <Alert color="orange" ref={alertTarget} tabIndex={-1} mb="md" title="Temporary grant changed or expired">
        {alertRole ? 'The current assignment has a different duration or has expired.' : 'The reported grant is no longer assigned.'}
        {' '}Review the current roles below.
      </Alert>}
      {canAssignRoles && canReadRoles && <RoleAssignment active={active} roles={roles} user={user}
        isAssigningRole={isAssigningRole} onAssignRole={onAssignRole} />}
      {!roles?.length ? (
        <Text c="dimmed" size="sm">No roles assigned.</Text>
      ) : (
        <Stack gap={0}>
          {roles.map((role, index) => (
            <Group key={role.id} justify="space-between" py="sm"
              {...(matches && role === alertRole && { ref: alertTarget, tabIndex: -1, bg: 'var(--mw-primary-light)', px: 'sm' })}
              style={{ borderBottom: index === roles.length - 1 ? undefined : '1px solid var(--mw-border)' }}>
              <Group gap="xs" style={{ overflowWrap: 'anywhere' }}>
                {matches && role === alertRole && <Text size="sm" fw={700}>Health alert</Text>}
                <Text size="sm">{roleLabel(role)}</Text>
                {role.assignedUntil && <Text size="sm" fw={600}>Temporary · expires {formatDateTime(role.assignedUntil)}</Text>}
                {role.isSystemRole && <Text c="dimmed" size="xs">System role</Text>}
              </Group>
              {canAssignRoles && (
                <Button aria-label={`Remove ${roleLabel(role)}`} mih={44} color="red" variant="subtle"
                  disabled={!!pendingRoleId} onClick={() => setRemovingId(role.id)}>Remove</Button>
              )}
            </Group>
          ))}
        </Stack>
      )}
      {canAssignRoles && removing && <ConfirmModal opened={active} title="Remove role?" confirmLabel="Remove role"
        message={`Remove ${roleLabel(removing)} from ${user.displayName} (${user.email})? They will lose access granted only by this role.`}
        loading={!!pendingRoleId} onClose={() => !pendingRoleId && setRemovingId(null)}
        onConfirm={() => onUnassignRole(removing.id, () => setRemovingId(null))} />}
    </SectionCard>
  );
}

function useRoleAlert(active: boolean, roles?: UserRoleListItem[]) {
  const [params] = useSearchParams();
  const alertRoleId = active ? params.get('roleId') : null;
  const expectedExpiry = params.get('expectedExpiry');
  const alertRole = roles?.find(role => role.id === alertRoleId);
  const expires = Date.parse(alertRole?.assignedUntil ?? '');
  const matches = useGrantActive(expires) && expires === Date.parse(expectedExpiry ?? '');
  const alertTarget = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!alertRoleId) return;
    alertTarget.current?.focus({ preventScroll: true });
    alertTarget.current?.scrollIntoView?.({ block: 'center' });
  }, [alertRoleId, expectedExpiry, matches]);
  return { alertRoleId, alertRole, alertTarget, matches };
}

type AssignmentProps = Pick<UserDetailViewProps, 'user' | 'isAssigningRole' | 'onAssignRole'> & {
  active: boolean;
  roles?: UserRoleListItem[];
};

function useRoleAssignment({ active, roles, onAssignRole }: AssignmentProps) {
  const allRolesQuery = useQuery({
    queryKey: ['roles', 'all'],
    queryFn: getAllRoles,
    enabled: active,
  });

  const assignableRoleOptions = useMemo(() => {
    const availableRoles = allRolesQuery.data;
    if (!availableRoles?.length) return [];
    const assignedIds = new Set(roles?.map((assigned) => assigned.id));
    return availableRoles
      .filter((role) => role.isActive && !assignedIds.has(role.id))
      .map((role) => ({ value: role.id, label: roleLabel(role), permissions: role.permissions }));
  }, [allRolesQuery.data, roles]);
  const [roleToAssign, setRoleToAssign] = useState<string | null>(null);
  const [editingRole, setEditingRole] = useState(false);
  const [duration, setDuration] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const temporary = duration !== null && duration !== '0';
  const { approval, timeLeft, expiring } = useApprovalWindow();
  const selected = assignableRoleOptions.find(role => role.value === roleToAssign);
  const unrestricted = selected?.permissions.some(key => key.trim() === all);
  const needsApproval = temporary || unrestricted;
  const stale = approval && !timeLeft;
  const signInRequired = needsApproval && stale;

  const showFreshness = active && (stale || expiring);
  function selectRole(value: string | null) {
    setEditingRole(false);
    setReason('');
    setDuration(null);
    setRoleToAssign(value);
  }
  function grant() {
    if (selected && duration) onAssignRole(selected.value, selected.label, Number(duration), reason.trim(), () => selectRole(null));
  }
  return { allRolesQuery, assignableRoleOptions, selected, roleToAssign, selectRole, editingRole, setEditingRole,
    temporary, unrestricted, duration, setDuration, reason, setReason, showFreshness, needsApproval, signInRequired,
    timeLeft, expiring, grant };
}

type Assignment = ReturnType<typeof useRoleAssignment>;

function RoleAssignment(props: AssignmentProps) {
  const assignment = useRoleAssignment(props);
  const { allRolesQuery, assignableRoleOptions } = assignment;
  if (allRolesQuery.isError) return <ErrorState title="Could not load the role catalog"
    message={getApiErrorMessage(allRolesQuery.error)} onRetry={() => void allRolesQuery.refetch()} />;
  if (!allRolesQuery.isSuccess) return allRolesQuery.isLoading ? <FieldPlaceholder /> : null;
  if (!assignableRoleOptions.length) return <Text size="sm" c="dimmed" mb="md">{allRolesQuery.data.some(role => role.isActive)
    ? 'All active roles are assigned.' : 'No active roles are available.'}</Text>;
  return <RoleGrantForm assignment={assignment} user={props.user} isAssigningRole={props.isAssigningRole} />;
}

function RoleGrantForm({ assignment, user, isAssigningRole }: { assignment: Assignment; user: User; isAssigningRole: boolean }) {
  const { assignableRoleOptions, selected, roleToAssign, selectRole, editingRole, setEditingRole, duration, setDuration,
    showFreshness, needsApproval, temporary, timeLeft, expiring, unrestricted } = assignment;
  return <Stack gap="xs" mb="md">
    {selected && <UnsavedChanges subject="role grant" />}
    {showFreshness && !duration && !needsApproval && <ApprovalFreshness grant />}
    <Group gap="xs" align="end">
      <Select
        label="Role"
        placeholder="Select a role"
        styles={{ option: { overflowWrap: 'anywhere' } }}
        searchable
        nothingFoundMessage="No matching roles"
        w={{ base: '100%', sm: 200 }}
        data={assignableRoleOptions}
        value={roleToAssign}
        onInput={() => { if (selected) setEditingRole(true); }}
        onChange={selectRole}
      />
      <Select label="Access duration" w={{ base: '100%', sm: 210 }} placeholder="Choose duration" value={duration} disabled={!selected} allowDeselect={false}
        onChange={(value) => { if (value) setDuration(value); }}
        data={[
          { group: 'Temporary', items: [
            { value: '5', label: '5 minutes' }, { value: '15', label: '15 minutes' },
            { value: '30', label: '30 minutes' }, { value: '60', label: '1 hour' }, { value: '240', label: '4 hours' },
            { value: '480', label: '8 hours' }, { value: '1440', label: '24 hours' },
          ] },
          { group: 'No expiry', items: [{ value: '0', label: 'Permanent' }] },
        ]} />
    </Group>
    {selected && <>
      {editingRole && <Group gap="xs">
        <Text size="sm" role="status">Choose a different role or keep the current selection.</Text>
        <Button variant="default" mih={44} onClick={() => setEditingRole(false)}>Keep current role</Button>
      </Group>}
      <GrantSummary key={selected.value} selected={selected} user={user} permanent={duration === '0'} unrestricted={!!unrestricted} />
    </>}
    {showFreshness && needsApproval && <ApprovalFreshness grant />}
    <GrantActions assignment={assignment} isAssigningRole={isAssigningRole} />
    {needsApproval && timeLeft && !expiring && <Text size="sm" c="dimmed">Sign-in for approvals · {timeLeft}</Text>}
    {temporary && <Text size="sm" c="dimmed">The user may need to sign in again to receive this role.</Text>}
  </Stack>;
}

function GrantSummary({ selected, user, permanent, unrestricted }: {
  selected: NonNullable<Assignment['selected']>;
  user: User;
  permanent: boolean;
  unrestricted: boolean;
}) {
  const [inspecting, inspection] = useDisclosure(false);
  return <>
    <Text id="role-grant-summary" size="sm" fw={600} style={{ overflowWrap: 'anywhere' }}>
      Grant {selected.label} to <bdi>{user.displayName}</bdi> (<bdi>{user.email}</bdi>)
      {permanent && '. This assignment will not expire automatically.'}
    </Text>
    {unrestricted && <Text role="alert" id="unrestricted-grant" c="red" size="sm" fw={600}>
      Unrestricted access includes every current and future platform permission.
    </Text>}
    <Button variant="subtle" mih={44} style={{ alignSelf: 'start' }} aria-expanded={inspecting}
      aria-controls={inspecting ? 'grant-permissions' : undefined} onClick={inspection.toggle}>
      {inspecting ? 'Hide role permissions' : 'Inspect role permissions'}
    </Button>
    {inspecting && <Stack id="grant-permissions" role="group" aria-label={`${selected.label} permissions`} gap={4}>
      <PermissionList permissions={selected.permissions} />
    </Stack>}
  </>;
}

function GrantActions({ assignment, isAssigningRole }: { assignment: Assignment; isAssigningRole: boolean }) {
  const { temporary, signInRequired, reason, setReason, unrestricted, selected, editingRole, duration, grant } = assignment;
  return <Group gap="xs" align="end">
    {temporary && (!signInRequired || reason) && <TextInput label="Reason for access" w={{ base: '100%', sm: 280 }}
      maxLength={250} required value={reason} readOnly={!!signInRequired}
      description="Recorded in the audit log." onChange={(event) => setReason(event.currentTarget.value)} placeholder="Incident or change reference" />}
    {!signInRequired && <Button mih={44} aria-describedby={unrestricted ? 'role-grant-summary unrestricted-grant' : selected ? 'role-grant-summary' : undefined}
      disabled={editingRole || !selected || !duration || (temporary && !reason.trim())} loading={isAssigningRole}
      onClick={grant}>{temporary ? 'Grant temporary access' : duration ? 'Grant permanent access' : 'Grant access'}</Button>}
  </Group>;
}

function UserGroupsPanel({ groups }: { groups: UserGroup[] }) {
  return (
    <SectionCard title="Group membership">
      {groups.length === 0 ? (
        <Text c="dimmed" size="sm">Not a member of any group.</Text>
      ) : (
        <Stack gap={0}>
          {groups.map((group, index) => (
            <FieldRow key={group.id} label={group.name} value={group.description ?? '—'} last={index === groups.length - 1} />
          ))}
        </Stack>
      )}
    </SectionCard>
  );
}

function UserIdentitiesPanel({ user, identitiesQuery, canWrite, isUnlinkingIdentity, unlinkingProviderId, onUnlinkIdentity }: UserDetailViewProps) {
  const canReadProviders = hasPermission(useAuth().permissions, providersRead);
  const identities = identitiesQuery.data ?? [];
  const [selected, setSelected] = useState<string | null>(null);
  const pending = identities.find(item => item.providerId === selected && item.isQuarantined === false);
  return (
    <SectionCard title="Upstream identities">
      <Stack gap="xs" mb="md" maw="70ch" style={{ textWrap: 'pretty' }}>
        <Text size="sm">Only the account holder can connect a provider. Ask them to verify their identity in My Account → Connected identities.</Text>
        {canReadProviders && <Text size="sm">
          To share a connection link, open an active provider in <Anchor component={Link} to="/providers" inherit>Identity providers</Anchor> and
          choose Connection → Copy connection link.
        </Text>}
      </Stack>
      {identities.length === 0 ? (
        <Text c="dimmed" size="sm">No linked upstream identities.</Text>
      ) : (
        <Stack gap={0}>
          {identities.map((identity, index) => (
            <Group
              key={JSON.stringify([identity.providerId, identity.subjectId ?? identity.subject])}
              justify="space-between"
              wrap="nowrap"
              py="sm"
              style={{ borderBottom: index === identities.length - 1 ? undefined : '1px solid var(--mw-border)' }}
            >
              <Box style={{ minWidth: 0 }}>
                <Text fw={600} size="sm">{identity.providerName ?? identity.providerId}</Text>
                <Text c="dimmed" className="mw-mono" size="xs" truncate>{identity.subjectId ?? identity.subject}</Text>
                <Text size="xs" c={identity.isQuarantined !== false ? 'red' : 'dimmed'}>
                  {identity.isQuarantined !== false ? 'Quarantined — authentication and migration blocked' : 'Association evidence recorded'}
                </Text>
                <Text size="xs" c="dimmed">Evidence: {identity.associationEvidence ?? 'Unknown'}</Text>
              </Box>
              {canWrite && identity.isQuarantined === false && (
                <ActionIcon
                  aria-label={`Unlink ${identity.providerName ?? identity.providerId}`}
                  size={44}
                  color="red"
                  variant="subtle"
                  loading={isUnlinkingIdentity && unlinkingProviderId === identity.providerId}
                  onClick={() => setSelected(identity.providerId)}
                >
                  <Icon name="unlink" size={16} />
                </ActionIcon>
              )}
            </Group>
          ))}
        </Stack>
      )}
      {canWrite && pending && <ConfirmModal opened title="Unlink sign-in identity?"
        message={`${user.email} will lose this sign-in method through ${pending.providerName ?? pending.providerId}. You cannot restore the link here.`}
        confirmLabel="Unlink identity" loading={isUnlinkingIdentity}
        onConfirm={() => onUnlinkIdentity(pending.providerId, () => setSelected(null))}
        onClose={() => setSelected(null)} />}
    </SectionCard>
  );
}

function ProfileCard({ user, canWrite }: { user: User; canWrite: boolean }) {
  const queryClient = useQueryClient();
  const form = useForm({
    initialValues: { displayName: user.displayName },
    validate: { displayName: (value) => (value.trim() ? null : 'Required') },
  });

  const conflict = useSyncedForm(form, { displayName: user.displayName }, user.id);

  const save = useMutation({
    mutationFn: (values: typeof form.values) => api.users.updateUser(user.id, { displayName: values.displayName }),
    onSuccess: (_, values) => {
      form.resetDirty(values);
      notifications.show({ message: 'User updated', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['user', user.id] });
      void queryClient.invalidateQueries({ queryKey: ['users'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  return (
    <SectionCard title="Profile">
      {canWrite && form.isDirty() && <UnsavedChanges subject="profile" />}
      <form onSubmit={form.onSubmit((values) => { if (canWrite && !conflict) save.mutate(values); })}>
        <Stack gap="md">
          <FormConflict conflict={conflict} />
          <TextInput label="Display name" readOnly={!canWrite} {...form.getInputProps('displayName')} />
          {canWrite && (
            <Group justify="flex-end">
              <Button type="submit" loading={save.isPending} disabled={!form.isDirty() || !!conflict}>
                Save changes
              </Button>
            </Group>
          )}
        </Stack>
      </form>
      <Stack gap={0} mt="md">
        <FieldRow label="User ID" value={user.id} mono />
        <FieldRow label="Email" value={user.email} />
        <FieldRow label="Email verification" value={user.emailVerified ? 'Verified' : 'No current verification evidence'} />
        {(user.emailVerificationEvidence ?? []).map((evidence) => (
          <FieldRow key={JSON.stringify([evidence.providerId, evidence.issuer, evidence.email, evidence.verifiedAt])}
            label={evidence.providerId ? 'Provider evidence' : 'Independent evidence'}
            value={`${evidence.providerId ? `Provider ${evidence.providerId} · ` : ''}${evidence.issuer ?? 'Local email verification'} · ${formatDateTime(evidence.verifiedAt)}${evidence.withdrawnAt ? ' · Withdrawn' : ''}`} />
        ))}
        <FieldRow label="MFA" value={user.mfaEnabled ? 'Enabled' : 'Not enabled'} />
        <FieldRow label="Last sign-in" value={formatRelativeTime(user.lastLoginAt)} />
        <FieldRow label="Created" value={formatDateTime(user.createdAt)} last />
      </Stack>
    </SectionCard>
  );
}

function ResetPasswordModal({ userId, userName, onClose }: { userId: string; userName: string; onClose: () => void }) {
  const queryClient = useQueryClient();
  const form = useForm({
    initialValues: { newPassword: '' },
    validate: { newPassword: (value) => (value.length >= 12 ? null : 'Use at least 12 characters') },
  });

  const mutation = useMutation({
    mutationFn: (values: typeof form.values) => api.users.resetUserPassword(userId, { newPassword: values.newPassword }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['user', userId], exact: true });
      void queryClient.invalidateQueries({ queryKey: ['audit-entries'] });
      void queryClient.invalidateQueries({ queryKey: ['overview', 'audit'] });
      notifications.show({ message: 'Password reset', color: 'green' });
      onClose();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  return (
    <Modal opened onClose={onClose} title={`Reset password for ${userName}`} centered>
      <form onSubmit={form.onSubmit((values) => mutation.mutate(values))}>
        <Stack gap="md">
          <ApprovalFreshness />
          <PasswordInput label="New temporary password" description="Use at least 12 characters. Change at next sign-in." required {...form.getInputProps('newPassword')} />
          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={mutation.isPending}>
              Reset password
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
