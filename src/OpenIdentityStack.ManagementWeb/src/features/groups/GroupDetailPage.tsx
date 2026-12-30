import { ApprovalFreshness } from '@/components/ApprovalFreshness';
import { DetailPlaceholder, RowPlaceholders } from '@/components/Loading';
import { Modal } from '@/components/Modal';
import {
  Avatar,
  Box,
  Button,
  Group,
  Select,
  Stack,
  Tabs,
  Text,
  TextInput,
  Textarea,
} from '@mantine/core';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient, type UseQueryResult } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { Navigate, useParams } from 'react-router';
import { useSectionTab } from '@/lib/use-section-tab';
import type { Group as GroupModel, GroupMapping, GroupMember } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { IdentityPlaceholder, DataTable, type Column } from '@/components/DataTable';
import { AddMembersModal } from './AddMembersModal';
import { RowMenu } from '@/components/RowMenu';
import { ConfirmModal } from '@/components/ConfirmModal';
import { BackLink, DetailError, DetailHeader, ErrorState, MetaStrip, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { getAllRoles, roleLabel } from '@/lib/roles';
import { useAuth } from '@/lib/auth-context';
import { ChangeImpactButton, RemovalReview } from '@/components/ChangeImpactButton';
import { groupsDelete, groupsManageMembers, groupsWrite, rolesRead, usersRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { formatDateTime, getInitials } from '@/lib/format';
import { useSyncedForm } from '@/lib/use-synced-form';
import { FormConflict } from '@/components/FormConflict';
import { UnsavedChanges, UnsavedChangesGroup } from '@/components/UnsavedChanges';
import { useDraftDismissal } from '@/components/useDraftDismissal';

function useGroupMembers(groupId: string) {
  const queryClient = useQueryClient();
  const [addMemberOpened, addMemberControls] = useDisclosure(false);
  const [page, setPage] = useState(1);
  const pageSize = 25;
  const [removal, setRemoval] = useState<{ groupId: string; userId: string } | null>(null);

  const membersQuery = useQuery({
    queryKey: ['group', groupId, 'members', { page, pageSize }],
    queryFn: () => api.groups.getGroupMembers(groupId, { page, pageSize }),
    // Keep the previous page visible while paging within the same group, but never
    // show another group's members when the route param changes.
    placeholderData: (previousData, previousQuery) =>
      previousQuery?.queryKey[1] === groupId ? previousData : undefined,
  });
  const invalidateMembers = () => {
    void queryClient.invalidateQueries({ queryKey: ['group', groupId, 'members'] });
  };
  const removeMember = useMutation({
    mutationFn: (member: GroupMember) => api.groups.removeMemberFromGroup(groupId, member.userId),
    onSuccess: (_, member) => {
      notifications.show({ message: 'Member removed', color: 'green' });
      setRemoval(null);
      invalidateMembers();
      void queryClient.invalidateQueries({ queryKey: ['user', member.userId, 'groups'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const memberToRemove = removal?.groupId === groupId && membersQuery.isSuccess
    ? membersQuery.data.items.find(member => member.userId === removal.userId) : undefined;
  // A full page may have a successor even when the API omits the page token.
  const hasNextPage = membersQuery.data?.items.length === pageSize;
  const completeMembers = page === 1 && !membersQuery.isPlaceholderData && !hasNextPage && !membersQuery.data?.nextPageToken
    ? membersQuery.data?.items : undefined;
  return { membersQuery, page, setPage, hasNextPage, completeMembers, invalidateMembers, memberToRemove,
    removeMember, setRemoval, addMemberOpened, addMemberControls };
}

function useGroupMappings(groupId: string, canReadRoles: boolean, visible: boolean) {
  const queryClient = useQueryClient();
  const [addMappingOpened, addMappingControls] = useDisclosure(false);
  const [removingId, setRemovingId] = useState<string | null>(null);
  const mappingsQuery = useQuery({
    queryKey: ['group', groupId, 'mappings'],
    queryFn: () => api.groups.getGroupMappings(groupId),
  });
  const mappedRoles = useQuery({
    queryKey: ['roles', 'all'],
    queryFn: getAllRoles,
    enabled: canReadRoles && visible && !!mappingsQuery.data?.items.some(mapping => mapping.type === 'Role'),
    select: roles => new Map(roles.map(role => [role.id, roleLabel(role)])),
  });

  const invalidateMappings = () => {
    void queryClient.invalidateQueries({ queryKey: ['group', groupId, 'mappings'] });
  };
  const removeMapping = useMutation({
    mutationFn: (mapping: GroupMapping) => api.groups.removeGroupMapping(groupId, mapping.id),
    onSuccess: () => {
      notifications.show({ message: 'Mapping removed', color: 'green' });
      setRemovingId(null);
      invalidateMappings();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const mappings = (mappingsQuery.data?.items ?? []).map(mapping => ({
    ...mapping,
    label: mapping.type === 'Role' && canReadRoles && mappedRoles.isSuccess
      ? mappedRoles.data.get(mapping.value) ?? mapping.value : mapping.value,
  }));
  const removing = mappings.find(mapping => mapping.id === removingId);
  const count = mappingsQuery.isError ? 'unavailable' : mappingsQuery.isLoading ? '…' : mappings.length;
  return { groupId, mappingsQuery, mappings, count, removing, setRemovingId, invalidateMappings, removeMapping,
    addMappingOpened, addMappingControls };
}

export function GroupDetailPage() {
  const { groupId = '' } = useParams();
  const section = useSectionTab('members', 'mappings', 'settings');
  const auth = useAuth();
  const queryClient = useQueryClient();
  const canWrite = hasPermission(auth.permissions, groupsWrite);
  // Membership endpoints require groups:manage-members; deletion requires groups:delete —
  // both are authorized independently of groups:write.
  const canManageMembers = hasPermission(auth.permissions, groupsManageMembers);
  const canReadUsers = hasPermission(auth.permissions, usersRead);
  const canAddMembers = canManageMembers && canReadUsers;
  const canDelete = hasPermission(auth.permissions, groupsDelete);
  const canReadRoles = hasPermission(auth.permissions, rolesRead);

  const groupQuery = useQuery({ queryKey: ['group', groupId], queryFn: () => api.groups.getGroup(groupId) });
  const members = useGroupMembers(groupId);
  const { membersQuery, page, setPage, hasNextPage, setRemoval, addMemberControls } = members;
  const mappingState = useGroupMappings(groupId, canReadRoles, section.value === 'mappings');

  const removeGroup = useMutation({
    mutationFn: (id: string) => api.groups.deleteGroup(id),
    onSuccess: () => {
      notifications.show({ message: 'Group deleted', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['groups'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  if (removeGroup.isSuccess) return <Navigate to="/groups" replace />;
  if (groupQuery.isLoading) {
    return <DetailPlaceholder title="Members" meta={1} tabs={3} rows={5} columns={3} />;
  }
  if (groupQuery.isError || !groupQuery.data) {
    return <DetailError title="Group details" back="Back to groups" to="/groups"
      message={getApiErrorMessage(groupQuery.error)} onRetry={() => void groupQuery.refetch()} />;
  }

  const group = groupQuery.data;
  const memberCount = group.memberCount;

  return (
    <UnsavedChangesGroup key={group.id}>
      <BackLink label="Back to groups" to="/groups" />
      <DetailHeader
        icon="users-round"
        title={group.name}
        tabLabel={`${group.name} · Group`}
        description={group.description ?? undefined}
        actions={
          canAddMembers ? (
            <Button variant="default" mih={44} disabled={!membersQuery.isSuccess} leftSection={<Icon name="user-plus" size={16} />} onClick={addMemberControls.open}>
              Add members
            </Button>
          ) : undefined
        }
      />

      <MetaStrip
        items={[
          { label: 'Created', value: formatDateTime(group.createdAt) },
        ]}
      />

      <Tabs key={group.id} {...section} color="blue" keepMounted={false} keepMountedMode="display-none">
        <Tabs.List mb="lg">
          <Tabs.Tab value="members">Members{membersQuery.isError ? ' (unavailable)' : memberCount !== undefined ? ` (${memberCount})` : ''}</Tabs.Tab>
          <Tabs.Tab value="mappings">Mappings ({mappingState.count})</Tabs.Tab>
          <Tabs.Tab value="settings">Settings</Tabs.Tab>
        </Tabs.List>

        <Tabs.Panel value="members">
          {!canReadUsers && <Text mb="sm" size="sm">Directory read permission is required to open user profiles or search for new members.</Text>}
          {membersQuery.isError ? <ErrorState title="Members unavailable" message={getApiErrorMessage(membersQuery.error)}
            onRetry={() => void membersQuery.refetch()} /> : <GroupMembersPanel
            members={membersQuery.data?.items ?? []}
            isLoading={membersQuery.isLoading}
            isRefreshing={membersQuery.isPlaceholderData}
            isFetching={membersQuery.isFetching}
            page={page}
            hasNextPage={hasNextPage}
            onPageChange={setPage}
            canReadUsers={canReadUsers}
            canManageMembers={canManageMembers}
            onRemoveMember={({ userId }) => setRemoval({ groupId, userId })}
          />}
        </Tabs.Panel>

        <Tabs.Panel value="mappings">
          <GroupMappingsPanel state={mappingState} canWrite={canWrite} />
        </Tabs.Panel>

        <Tabs.Panel value="settings" keepMounted>
          <GroupSettings group={group} canWrite={canWrite} canDelete={canDelete}
            deleting={removeGroup.isPending} onDelete={() => removeGroup.mutate(group.id)} />
        </Tabs.Panel>
      </Tabs>

      <GroupDialogs group={group} members={members} mappings={mappingState} canWrite={canWrite} canReadRoles={canReadRoles}
        canManageMembers={canManageMembers} canAddMembers={canAddMembers} />
    </UnsavedChangesGroup>
  );
}

function GroupDialogs({ group, members, mappings, canWrite, canReadRoles, canManageMembers, canAddMembers }: {
  group: GroupModel;
  members: ReturnType<typeof useGroupMembers>;
  mappings: ReturnType<typeof useGroupMappings>;
  canWrite: boolean;
  canReadRoles: boolean;
  canManageMembers: boolean;
  canAddMembers: boolean;
}) {
  const { memberToRemove, removeMember, setRemoval, addMemberOpened, addMemberControls, completeMembers, invalidateMembers } = members;
  const { groupId, mappingsQuery, removing, removeMapping, setRemovingId, addMappingOpened, addMappingControls, invalidateMappings } = mappings;
  return <>
    {canManageMembers && <ConfirmModal opened={!!memberToRemove} title="Remove member?" confirmLabel="Remove member"
      message={`Remove ${memberToRemove?.displayName} (${memberToRemove?.email}) from ${group.name}? They will lose access granted only through this group.`}
      loading={removeMember.isPending} onClose={() => !removeMember.isPending && setRemoval(null)}
      onConfirm={() => memberToRemove && removeMember.mutate(memberToRemove)} />}
    {canWrite && mappingsQuery.isSuccess && removing && <RemovalReview
      message={removing.type === 'Role'
        ? `Remove the role mapping ${removing.label} from ${group.name}? Members will lose any access granted only by this mapping.`
        : `Remove the claim mapping ${removing.value} from ${group.name}? This claim will no longer match the group. Users who rely on it may lose access.`}
      impact={removing.type === 'Role' ? { subjectId: groupId, change: 'remove-mapping', target: removing.id, label: removing.label } : undefined}
      loading={removeMapping.isPending}
      onConfirm={() => removeMapping.mutate(removing)}
      onClose={() => setRemovingId(null)}
    />}
    {canAddMembers && addMemberOpened && (
      <AddMembersModal key={`members-${group.id}`} group={group} invalidateMembers={invalidateMembers} onClose={addMemberControls.close}
        completeMembers={completeMembers} />
    )}
    {canWrite && mappingsQuery.isSuccess && addMappingOpened && (
      <AddMappingModal
        groupId={groupId}
        canReadRoles={canReadRoles}
        invalidateMappings={invalidateMappings}
        onClose={addMappingControls.close}
      />
    )}
  </>;
}

function GroupMembersPanel({
  members,
  isLoading,
  isRefreshing,
  isFetching,
  page,
  hasNextPage,
  onPageChange,
  canReadUsers,
  canManageMembers,
  onRemoveMember,
}: {
  members: GroupMember[];
  isLoading: boolean;
  isRefreshing: boolean;
  isFetching: boolean;
  page: number;
  hasNextPage: boolean;
  onPageChange: (page: number | ((current: number) => number)) => void;
  canReadUsers: boolean;
  canManageMembers: boolean;
  onRemoveMember: (member: GroupMember) => void;
}) {
  const columns: Column<GroupMember>[] = [
    {
      key: 'member',
      header: 'User',
      placeholder: <IdentityPlaceholder size={34} avatar />,
      render: (member) => (
        <Group gap="sm" wrap="nowrap">
          <Avatar color="blue" name={member.displayName} size={34} radius="xl">
            {getInitials(member.displayName)}
          </Avatar>
          <Box style={{ minWidth: 0, overflowWrap: 'anywhere' }}>
            <Text fw={600} size="sm">
              {member.displayName}
            </Text>
            <Text c="dimmed" size="xs">
              {member.email}
            </Text>
          </Box>
        </Group>
      ),
    },
    {
      key: 'actions',
      header: '',
      align: 'right',
      width: 48,
      render: (member) => (
        <RowMenu
          label={`Row actions for ${member.email}`}
          items={[
            { label: 'Remove from group', icon: 'user-minus', danger: true, disabled: !canManageMembers, onClick: () => onRemoveMember(member) },
          ]}
        />
      ),
    },
  ];

  return (
    <>
      <DataTable
        columns={columns}
        rows={members}
        getRowKey={(member) => member.userId}
        rowLabel={(member) => `Open ${member.displayName} (${member.email})`}
        rowLink={canReadUsers ? member => ({ to: `/users/${member.userId}` }) : undefined}
        isLoading={isLoading}
        isRefreshing={isRefreshing}
        emptyIcon="users"
        emptyTitle="No members"
      />
      {(page > 1 || hasNextPage) && (
        <Group justify="space-between" mt="md">
          <Text c="dimmed" size="sm">
            Page {page}
          </Text>
          <Group gap="sm">
            <Button
              variant="default"
              mih={44}
              leftSection={<Icon name="arrow-left" size={14} />}
              disabled={page <= 1 || isFetching}
              onClick={() => onPageChange((current) => Math.max(1, current - 1))}
            >
              Previous
            </Button>
            <Button
              variant="default"
              mih={44}
              rightSection={<Icon name="arrow-right" size={14} />}
              disabled={!hasNextPage || isFetching}
              onClick={() => onPageChange((current) => current + 1)}
            >
              Next
            </Button>
          </Group>
        </Group>
      )}
    </>
  );
}

function GroupMappingsPanel({ state, canWrite }: { state: ReturnType<typeof useGroupMappings>; canWrite: boolean }) {
  const { groupId, mappingsQuery, mappings, setRemovingId, addMappingControls } = state;
  if (mappingsQuery.isError) return <ErrorState title="Mappings unavailable" message={getApiErrorMessage(mappingsQuery.error)}
    onRetry={() => void mappingsQuery.refetch()} />;
  if (mappingsQuery.isLoading) return <RowPlaceholders rows={3} columns={3} height={36} />;
  return (
    <SectionCard
      title="External mappings"
      right={canWrite ? <Button mih={44} leftSection={<Icon name="plus" size={14} />} onClick={addMappingControls.open}>Add mapping</Button> : undefined}
    >
      {mappings.length === 0 ? (
        <Text c="dimmed" size="sm">No mappings configured.</Text>
      ) : (
        <Stack gap="xs">
          {mappings.map((mapping) => (
            <Group key={mapping.id} justify="space-between" gap="sm">
              <Stack gap={2} style={{ minWidth: 0, flex: '1 1 240px' }}>
                <Text size="sm" fw={600}>{mapping.type}</Text>
                <Text id={`mapping-${mapping.id}`} className="mw-mono" size="sm" style={{ overflowWrap: 'anywhere' }}>{mapping.label}</Text>
              </Stack>
              <Group gap="xs">
                {mapping.type === 'Role' && <ChangeImpactButton subjectId={groupId} change="remove-mapping" target={mapping.id} label={mapping.label} />}
                {canWrite && <Button color="red" mih={44} variant="subtle" aria-describedby={`mapping-${mapping.id}`}
                  onClick={() => setRemovingId(mapping.id)}>Remove</Button>}
              </Group>
            </Group>
          ))}
        </Stack>
      )}
    </SectionCard>
  );
}

function MappingRoleSelect({ rolesQuery, value, error, onChange }: {
  rolesQuery: UseQueryResult<Awaited<ReturnType<typeof getAllRoles>>>;
  value: string;
  error: ReactNode;
  onChange: (value: string) => void;
}) {
  if (rolesQuery.isError) return <ErrorState title="Could not load roles" message={getApiErrorMessage(rolesQuery.error)}
    onRetry={() => void rolesQuery.refetch()} />;
  if (rolesQuery.isPending) return <Text size="sm" role="status">Loading roles…</Text>;
  if (!rolesQuery.data.length) return <Text size="sm">No roles are available to map.</Text>;
  return <Select
    label="Role"
    placeholder="Select a role"
    searchable
    nothingFoundMessage="No matching roles"
    required
    styles={{ option: { overflowWrap: 'anywhere' } }}
    data={rolesQuery.data.map((role) => ({ value: role.id, label: roleLabel(role) }))}
    value={value || null}
    error={error}
    onChange={(id) => onChange(id ?? '')}
  />;
}

function AddMappingModal({
  groupId,
  canReadRoles,
  invalidateMappings,
  onClose,
}: {
  groupId: string;
  canReadRoles: boolean;
  invalidateMappings: () => void;
  onClose: () => void;
}) {
  const form = useForm({
    initialValues: { type: (canReadRoles ? 'Role' : 'Claim') as 'Role' | 'Claim', value: '' },
    validate: { value: (value) => (value.trim() ? null : 'Required') },
  });

  // Role mappings are persisted by role ID (AddGroupMapping treats the value as the target
  // role identifier), so offer a role picker rather than a free-text name field.
  const rolesQuery = useQuery({
    queryKey: ['roles', 'all'],
    queryFn: getAllRoles,
    enabled: canReadRoles && form.values.type === 'Role',
  });
  const selectedRole = form.values.type === 'Role' && canReadRoles && rolesQuery.isSuccess
    ? rolesQuery.data.find(role => role.id === form.values.value) : undefined;
  const ready = form.values.type === 'Role' ? !!selectedRole : !!form.values.value.trim();

  const mutation = useMutation({
    mutationFn: (values: typeof form.values) => api.groups.addGroupMapping(groupId, values, selectedRole && roleLabel(selectedRole)),
    onSuccess: () => {
      notifications.show({ message: 'Mapping added', color: 'green' });
      invalidateMappings();
      onClose();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const draft = useDraftDismissal(form.isDirty(), onClose, 'Discard mapping draft?');
  return (
    <Modal opened {...draft.modal} title="Add mapping" centered>
      <form onSubmit={form.onSubmit((values) => { if (ready) mutation.mutate(values); })}>
        <Stack gap="md">
          <ApprovalFreshness />
          {canReadRoles ? <Select
            label="Type"
            data={['Role', 'Claim']}
            allowDeselect={false}
            value={form.values.type}
            onChange={(value) => {
              if (!value) return;
              form.setFieldValue('type', value as 'Role' | 'Claim');
              form.setFieldValue('value', '');
            }}
          /> : <Text size="sm">Role mappings require permission to read roles (roles:read). You can add a claim mapping.</Text>}
          {form.values.type === 'Role' ? canReadRoles && (
            <MappingRoleSelect rolesQuery={rolesQuery} value={form.values.value} error={form.errors.value}
              onChange={(value) => form.setFieldValue('value', value)} />
          ) : (
            <TextInput
              label="Claim"
              description="The upstream claim to match, as claimType or claimType:claimValue."
              placeholder="group:engineering"
              required
              {...form.getInputProps('value')}
            />
          )}
          {selectedRole && <>
            <Text id="mapping-summary" size="sm" fw={600} style={{ overflowWrap: 'anywhere' }}>Map this group to {roleLabel(selectedRole)}</Text>
            <ChangeImpactButton inline key={selectedRole.id} subjectId={groupId} change="add-mapping"
              target={selectedRole.id} label={roleLabel(selectedRole)} />
          </>}
          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" onClick={draft.modal.onClose}>
              Cancel
            </Button>
            <Button type="submit" aria-describedby={selectedRole ? 'mapping-summary' : undefined} disabled={!ready} loading={mutation.isPending}>
              Add mapping
            </Button>
          </Group>
        </Stack>
      </form>
      {draft.confirmation}
    </Modal>
  );
}

function GroupSettings({ group, canWrite, canDelete, deleting, onDelete }: {
  group: GroupModel; canWrite: boolean; canDelete: boolean; deleting: boolean; onDelete: () => void;
}) {
  const queryClient = useQueryClient();
  const [confirmDeleteOpened, confirmDeleteControls] = useDisclosure(false);
  const form = useForm({
    initialValues: { name: group.name, description: group.description ?? '' },
    validate: { name: (value) => (value.trim() ? null : 'Required') },
  });

  const conflict = useSyncedForm(form, { name: group.name, description: group.description ?? '' }, group.id);

  const save = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.groups.updateGroup(group.id, { name: values.name, description: values.description || null }),
    onSuccess: (_, values) => {
      form.resetDirty(values);
      notifications.show({ message: 'Group updated', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['group', group.id], exact: true });
      void queryClient.invalidateQueries({ queryKey: ['groups'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  return (
    <Stack gap="lg">
      {canWrite && form.isDirty() && <UnsavedChanges subject="group" />}
      <SectionCard title="General">
        <form onSubmit={form.onSubmit((values) => { if (canWrite && !conflict) save.mutate(values); })}>
          <Stack gap="md">
            <FormConflict conflict={conflict} />
            <TextInput label="Group name" readOnly={!canWrite} {...form.getInputProps('name')} />
            <Textarea label="Description" autosize minRows={2} readOnly={!canWrite} {...form.getInputProps('description')} />
            {canWrite && (
              <Group justify="flex-end">
                <Button type="submit" loading={save.isPending} disabled={!form.isDirty() || !!conflict}>
                  Save changes
                </Button>
              </Group>
            )}
          </Stack>
        </form>
      </SectionCard>

      {canDelete && (
        <SectionCard title="Delete group" description="Deleting a group removes its delegated access. Members keep their individual roles." danger>
          <Button color="red" variant="light" leftSection={<Icon name="trash-2" size={16} />} onClick={confirmDeleteControls.open}>
            Delete group
          </Button>
        </SectionCard>
      )}

      <ConfirmModal
        opened={confirmDeleteOpened}
        title="Delete group"
        message={`Permanently delete ${group.name}? This cannot be undone.`}
        confirmLabel="Delete group"
        loading={deleting}
        onConfirm={onDelete}
        onClose={confirmDeleteControls.close}
      />
    </Stack>
  );
}
