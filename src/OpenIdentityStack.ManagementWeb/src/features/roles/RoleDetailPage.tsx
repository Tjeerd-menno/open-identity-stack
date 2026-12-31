import { ApprovalFreshness } from '@/components/ApprovalFreshness';
import { DetailPlaceholder } from '@/components/Loading';
import { Button, Group, Select, Stack, Tabs, Text, TextInput, Textarea } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { Navigate, useParams } from 'react-router';
import { useSectionTab } from '@/lib/use-section-tab';
import { UnsavedChanges } from '@/components/UnsavedChanges';
import type { Role } from '@openidentitystack/admin-api-client';
import { ChangeImpactButton, RemovalReview } from '@/components/ChangeImpactButton';
import { Icon } from '@/components/Icon';
import { ConfirmModal } from '@/components/ConfirmModal';
import { BackLink, DetailError, DetailHeader, MetaStrip, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { rolesDelete, rolesWrite } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { roleLabel } from '@/lib/roles';
import { useSyncedForm } from '@/lib/use-synced-form';
import { FormConflict } from '@/components/FormConflict';
import { PermissionLabel } from './PermissionList';
import { usePermissionCatalog } from './use-permission-catalog';

/** Group permission strings by their resource family, keeping the original key. */
function groupPermissions(permissions: string[]) {
  const byFamily = new Map<string, string[]>();
  for (const permission of permissions) {
    const family = permission.split(':', 1)[0];
    let items = byFamily.get(family);
    if (!items) {
      items = [];
      byFamily.set(family, items);
    }
    items.push(permission);
  }
  return Array.from(byFamily, ([family, items]) => ({ family, items }));
}

export function RoleDetailPage() {
  const { roleId = '' } = useParams();
  const section = useSectionTab('permissions', 'settings');
  const auth = useAuth();

  const roleQuery = useQuery({ queryKey: ['role', roleId], queryFn: () => api.roles.getRole(roleId) });

  if (roleQuery.isLoading) {
    return <DetailPlaceholder title="Platform permissions" meta={2} tabs={2} rows={4} />;
  }
  if (roleQuery.isError || !roleQuery.data) {
    return <DetailError title="Role details" back="Back to roles" to="/roles"
      message={getApiErrorMessage(roleQuery.error)} onRetry={() => void roleQuery.refetch()} />;
  }

  const role = roleQuery.data;
  const canWrite = !role.isSystemRole && hasPermission(auth.permissions, rolesWrite);
  const canDelete = !role.isSystemRole && hasPermission(auth.permissions, rolesDelete);

  return (
    <div>
      <BackLink label="Back to roles" to="/roles" />
      <DetailHeader
        icon="shield"
        title={role.displayName}
        tabLabel={`${roleLabel(role)} · Role`}
        description={role.description && role.description !== role.name ? `${role.name} · ${role.description}` : role.name}
      />

      <MetaStrip
        items={[
          { label: 'Type', value: role.isSystemRole ? 'System' : 'Custom' },
          { label: 'Status', value: role.isActive ? 'Active' : 'Inactive' },
        ]}
      />

      <Tabs key={role.id} {...section} color="blue" keepMounted={false} keepMountedMode="display-none">
        <Tabs.List mb="lg">
          <Tabs.Tab value="permissions">Permissions ({role.permissions.length})</Tabs.Tab>
          <Tabs.Tab value="settings">Settings</Tabs.Tab>
        </Tabs.List>

        <Tabs.Panel value="permissions">
          <RolePermissions role={role} canEdit={canWrite} />
        </Tabs.Panel>

        <Tabs.Panel value="settings" keepMounted>
          <RoleSettings role={role} canWrite={canWrite} canDelete={canDelete} />
        </Tabs.Panel>
      </Tabs>
    </div>
  );
}

const isWildcardPermission = (permission: string) => permission === '*' || permission.endsWith(':*');

function RolePermissions({ role, canEdit }: { role: Role; canEdit: boolean }) {
  const queryClient = useQueryClient();
  const [permToAdd, setPermToAdd] = useState<string | null>(null);
  const [removing, setRemoving] = useState<string | null>(null);
  // A wildcard grant is broad and irreversible at a click; hold it for explicit confirmation
  // before saving (which is what acknowledges the wildcard to the API).
  const [pendingWildcard, setPendingWildcard] = useState<string | null>(null);

  const catalogQuery = usePermissionCatalog(canEdit || role.permissions.length > 0);

  const save = useMutation({
    mutationFn: (permissions: string[]) =>
      api.roles.updateRole(role.id, {
        displayName: role.displayName,
        description: role.description ?? null,
        permissions,
        acknowledgeWildcardGrant: permissions.some(isWildcardPermission),
      }),
    onSuccess: () => {
      notifications.show({ message: 'Permissions updated', color: 'green' });
      setPermToAdd(null);
      setPendingWildcard(null);
      setRemoving(null);
      void queryClient.invalidateQueries({ queryKey: ['role', role.id] });
      void queryClient.invalidateQueries({ queryKey: ['roles'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const addPermission = (permission: string) => {
    if (isWildcardPermission(permission)) {
      setPendingWildcard(permission);
      return;
    }
    save.mutate([...role.permissions, permission]);
  };

  const assignable = useMemo(() => {
    const assignedPermissions = new Set(role.permissions);
    return (catalogQuery.data?.items ?? [])
      .filter((item) => item.assignable && !assignedPermissions.has(item.permission))
      .map((item) => ({ value: item.permission, label: `${item.permission} — ${item.displayName}` }));
  }, [catalogQuery.data?.items, role.permissions]);
  const selected = assignable.find(item => item.value === permToAdd)?.value;

  return (
    <SectionCard
      title="Platform permissions"
      right={<PermissionPicker catalogQuery={catalogQuery} canEdit={canEdit} roleId={role.id} assignable={assignable}
        selected={selected} setPermToAdd={setPermToAdd} saving={save.isPending} addPermission={addPermission} />}
    >
      {canEdit && <ApprovalFreshness />}
      <AssignedPermissions role={role} catalogQuery={catalogQuery} saving={save.isPending}
        onRemove={canEdit ? setRemoving : undefined} />

      {canEdit && removing && role.permissions.includes(removing) && <RemovalReview
        message={`Remove ${removing} from ${roleLabel(role)}? Members who rely on this role for that permission will lose that access.`}
        impact={{ subjectId: role.id, change: 'remove-permission', target: removing, label: removing }}
        loading={save.isPending}
        onConfirm={() => save.mutate(role.permissions.filter(permission => permission !== removing))}
        onClose={() => setRemoving(null)}
      />}
      <ConfirmModal
        opened={canEdit && catalogQuery.isSuccess && selected === pendingWildcard}
        title="Grant a wildcard permission?"
        message={`"${pendingWildcard ?? ''}" grants every action in its scope. This is a broad, high-impact grant — confirm you intend to acknowledge it for this role.`}
        confirmLabel="Grant wildcard"
        danger={false}
        loading={save.isPending}
        onConfirm={() => pendingWildcard && save.mutate([...role.permissions, pendingWildcard])}
        onClose={() => setPendingWildcard(null)}
      />
    </SectionCard>
  );
}

function PermissionPicker({ catalogQuery, canEdit, roleId, assignable, selected, setPermToAdd, saving, addPermission }: {
  catalogQuery: ReturnType<typeof usePermissionCatalog>;
  canEdit: boolean;
  roleId: string;
  assignable: { value: string; label: string }[];
  selected?: string;
  setPermToAdd: (value: string | null) => void;
  saving: boolean;
  addPermission: (permission: string) => void;
}) {
  if (catalogQuery.isError) return <Group gap="xs">
    <Text size="sm" c="red" role="alert">Could not load the permission catalog.</Text>
    <Button mih={44} variant="default" loading={catalogQuery.isFetching} onClick={() => void catalogQuery.refetch()}>Retry</Button>
  </Group>;
  if (!canEdit) return null;
  if (catalogQuery.isLoading) return <Text size="sm" role="status">Loading permission catalog…</Text>;
  if (!assignable.length) return <Text size="sm" c="dimmed">No more permissions available to add.</Text>;
  return <Group gap="xs" maw="100%">
    <Select
      aria-label="Permission to add"
      placeholder="Add a permission"
      searchable
      w={260}
      maw="100%"
      data={assignable}
      value={selected ?? null}
      onChange={setPermToAdd}
      nothingFoundMessage="No permissions match your search"
    />
    {selected && <ChangeImpactButton subjectId={roleId} change="add-permission" target={selected} label={selected} />}
    <Button
      mih={44}
      disabled={!selected}
      loading={saving}
      onClick={() => selected && addPermission(selected)}
    >
      Add
    </Button>
  </Group>;
}

function AssignedPermissions({ role, catalogQuery, saving, onRemove }: {
  role: Role;
  catalogQuery: ReturnType<typeof usePermissionCatalog>;
  saving: boolean;
  onRemove?: (permission: string) => void;
}) {
  const families = useMemo(() => groupPermissions(role.permissions), [role.permissions]);
  if (!families.length) return <Text c="dimmed" size="sm">This role grants no permissions.</Text>;
  return (
    <Stack gap="md">
      {families.map((family) => (
        <Group key={family.family} align="flex-start" gap="sm" style={{ overflowWrap: 'anywhere' }}>
          <Text className="mw-mono" fw={600} size="sm" style={{ flex: '0 1 160px' }}>
            {family.family}
          </Text>
          <Stack gap={6} style={{ flex: '1 1 320px', minWidth: 0 }}>
            {family.items.map((permission) => (
              <Group key={permission} gap="xs" justify="space-between">
                <PermissionLabel permission={permission} loading={catalogQuery.isLoading}
                  label={catalogQuery.data?.items.find(i => i.permission === permission)?.displayName} />
                {onRemove && <Group gap="xs">
                  <ChangeImpactButton subjectId={role.id} change="remove-permission" target={permission} label={permission} />
                  <Button aria-label={`Remove ${permission}`} color="red" mih={44} variant="subtle"
                    disabled={saving} onClick={() => onRemove(permission)}>Remove</Button>
                </Group>}
              </Group>
            ))}
          </Stack>
        </Group>
      ))}
    </Stack>
  );
}

function RoleSettings({ role, canWrite, canDelete }: {
  role: Role;
  canWrite: boolean;
  canDelete: boolean;
}) {
  const queryClient = useQueryClient();
  const [confirmDeleteOpened, confirmDeleteControls] = useDisclosure(false);
  const form = useForm({
    initialValues: { displayName: role.displayName, description: role.description ?? '' },
    validate: { displayName: (value) => (value.trim() ? null : 'Required') },
  });

  const conflict = useSyncedForm(form, { displayName: role.displayName, description: role.description ?? '' }, role.id);

  const save = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.roles.updateRole(role.id, {
        displayName: values.displayName,
        description: values.description || null,
        permissions: role.permissions,
        acknowledgeWildcardGrant: false,
      }),
    onSuccess: (_, values) => {
      form.resetDirty(values);
      notifications.show({ message: 'Role updated', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['role', role.id] });
      void queryClient.invalidateQueries({ queryKey: ['roles'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const remove = useMutation({
    mutationFn: () => api.roles.deleteRole(role.id),
    onSuccess: () => {
      notifications.show({ message: 'Role deleted', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['roles'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  if (remove.isSuccess) return <Navigate to="/roles" replace />;
  return (
    <Stack gap="lg">
      {canWrite && form.isDirty() && <UnsavedChanges subject="role" />}
      {canWrite && <ApprovalFreshness />}
      <SectionCard title="General">
        <form onSubmit={form.onSubmit((values) => { if (canWrite && !conflict) save.mutate(values); })}>
          <Stack gap="md">
            <FormConflict conflict={conflict} />
            <TextInput label="Display name" disabled={!canWrite} {...form.getInputProps('displayName')} />
            <Textarea label="Description" autosize minRows={2} disabled={!canWrite} {...form.getInputProps('description')} />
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
        <SectionCard title="Delete role" description="Deleting a role removes the permissions it grants from its members." danger>
          <Button
            color="red"
            variant="light"
            leftSection={<Icon name="trash-2" size={16} />}
            onClick={confirmDeleteControls.open}
          >
            Delete role
          </Button>
        </SectionCard>
      )}

      <ConfirmModal
        opened={canDelete && confirmDeleteOpened}
        title="Delete role"
        message={`Permanently delete ${roleLabel(role)}? This cannot be undone.`}
        confirmLabel="Delete role"
        loading={remove.isPending}
        onConfirm={() => remove.mutate()}
        onClose={confirmDeleteControls.close}
      />
    </Stack>
  );
}
