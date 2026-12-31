import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { Box, Button, Group, Stack, Text, TextInput, Textarea, ThemeIcon } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useDirectory } from '@/lib/useDirectory';
import type { RoleListItem } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { IdentityPlaceholder, type Column } from '@/components/DataTable';
import { FilterToolbar } from '@/components/FilterToolbar';
import { PagedTable } from '@/components/ListControls';
import { RowMenu } from '@/components/RowMenu';
import { ConfirmModal } from '@/components/ConfirmModal';
import { PageHeader } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { rolesDelete, rolesWrite } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { roleLabel } from '@/lib/roles';

export function RolesPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const canWrite = hasPermission(auth.permissions, rolesWrite);
  const canDelete = hasPermission(auth.permissions, rolesDelete);
  const { search, setSearch, page, setPage, pageSize, changePageSize, focusRowKey, rowLink } = useDirectory();
  const [createOpened, createControls] = useDisclosure(false);
  const [pendingDelete, setPendingDelete] = useState<RoleListItem | null>(null);

  const query = useQuery({
    queryKey: ['roles', { page, pageSize, search }],
    queryFn: () => api.roles.getRoles({ page, pageSize, search: search || undefined }),
    placeholderData: keepPreviousData,
  });

  const remove = useMutation({
    mutationFn: (role: RoleListItem) => api.roles.deleteRole(role.id),
    onSuccess: () => {
      notifications.show({ message: 'Role deleted', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['roles'] });
      setPendingDelete(null);
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const columns: Column<RoleListItem>[] = [
    {
      key: 'role',
      header: 'Role',
      placeholder: <IdentityPlaceholder size={36} />,
      render: (role) => (
        <Group gap="sm" wrap="nowrap">
          <ThemeIcon color="blue" radius="md" size={36} variant="light">
            <Icon name="shield" size={18} />
          </ThemeIcon>
          <Box style={{ minWidth: 0 }}>
            <Group gap="xs">
              <Text fw={600} size="sm">{role.displayName}</Text>
              {role.isSystemRole && <Text size="xs" c="dimmed">System</Text>}
            </Group>
            <Text c="dimmed" className="mw-mono" size="xs">{role.name}</Text>
          </Box>
        </Group>
      ),
    },
    {
      key: 'description',
      header: 'Description',
      render: (role) => <Text c="dimmed" size="sm" lineClamp={1}>{role.description ?? '—'}</Text>,
    },
    {
      key: 'permissions',
      header: 'Permissions',
      align: 'right',
      render: (role) => <Text size="sm">{role.permissions.length}</Text>,
    },
    {
      key: 'actions',
      header: '',
      align: 'right',
      width: 48,
      render: (role) => (
        <RowMenu
          label={`Row actions for ${roleLabel(role)}`}
          items={[
            {
              label: 'Delete role',
              icon: 'trash-2',
              danger: true,
              disabled: !canDelete || role.isSystemRole,
              onClick: () => setPendingDelete(role),
            },
          ]}
        />
      ),
    },
  ];

  return (
    <div>
      <PageHeader title="Roles" />

      <FilterToolbar
        noun="roles"
        search={search}
        onSearch={(value) => { setSearch(value); setPage(1); }}
        rows={pageSize}
        onRows={changePageSize}
        count={query.data?.totalCount}
      />
      {canWrite && <Button mb="md" leftSection={<Icon name="plus" size={16} />} onClick={createControls.open}>
        Create role
      </Button>}

      <PagedTable
        query={query}
        page={page}
        pageSize={pageSize}
        onPageChange={setPage}
        columns={columns}
        rowLabel={(role) => `Open ${roleLabel(role)}`}
        focusRowKey={focusRowKey}
        rowLink={rowLink}
        emptyIcon="shield"
        emptyTitle="No roles"
      />

      {createOpened && <CreateRoleModal onClose={createControls.close} />}
      <ConfirmModal
        opened={canDelete && pendingDelete !== null}
        title="Delete role"
        message={`Delete ${pendingDelete ? roleLabel(pendingDelete) : 'this role'}? Members lose the permissions it grants.`}
        confirmLabel="Delete role"
        loading={remove.isPending}
        onConfirm={() => pendingDelete && remove.mutate(pendingDelete)}
        onClose={() => setPendingDelete(null)}
      />
    </div>
  );
}

function CreateRoleModal({ onClose }: { onClose: () => void }) {
  const queryClient = useQueryClient();
  const form = useForm({
    initialValues: { name: '', displayName: '', description: '' },
    validate: {
      name: (value) => (/^[a-z0-9-]+$/.test(value) ? null : 'Lowercase letters, numbers and hyphens only'),
      displayName: (value) => (value.trim() ? null : 'Required'),
    },
  });

  const mutation = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.roles.createRole({
        name: values.name,
        displayName: values.displayName,
        description: values.description || null,
        permissions: [],
        acknowledgeWildcardGrant: false,
      }),
    onSuccess: (role) => {
      notifications.show({ message: `Created ${role.displayName}`, color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['roles'] });
      onClose();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const draft = useDraftDismissal(form.isDirty(), onClose, 'Discard role draft?');
  return (
    <Modal opened {...draft.modal} title="Create role" centered>
      <form onSubmit={form.onSubmit((values) => mutation.mutate(values))}>
        <Stack gap="md">
          <TextInput data-autofocus label="Role name" placeholder="billing-admin" required {...form.getInputProps('name')} />
          <TextInput label="Display name" placeholder="Billing admin" required {...form.getInputProps('displayName')} />
          <Textarea label="Description" placeholder="Manages billing applications and credentials." autosize minRows={2} {...form.getInputProps('description')} />
          <Text c="dimmed" size="sm">New roles start without permissions. Add permissions in the role details after creation.</Text>
          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" onClick={draft.modal.onClose}>Cancel</Button>
            <Button type="submit" loading={mutation.isPending}>Create role</Button>
          </Group>
        </Stack>
      </form>
      {draft.confirmation}
    </Modal>
  );
}
