import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { Anchor, Box, Button, Group, Stack, Text, TextInput, Textarea, ThemeIcon } from '@mantine/core';
import { Link } from 'react-router';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useDirectory } from '@/lib/useDirectory';
import type { GroupListItem } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { IdentityPlaceholder, type Column } from '@/components/DataTable';
import { FilterToolbar } from '@/components/FilterToolbar';
import { PagedTable } from '@/components/ListControls';
import { RowMenu } from '@/components/RowMenu';
import { ConfirmModal } from '@/components/ConfirmModal';
import { PageHeader } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { groupsDelete, groupsWrite } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';

export function GroupsPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const canWrite = hasPermission(auth.permissions, groupsWrite);
  // Deletion is authorized with groups:delete, independent of groups:write.
  const canDelete = hasPermission(auth.permissions, groupsDelete);
  const { search, setSearch, page, setPage, pageSize,
    changePageSize, focusRowKey, rowLink } = useDirectory();
  const [createOpened, createControls] = useDisclosure(false);
  const [pendingDelete, setPendingDelete] = useState<GroupListItem | null>(null);

  const query = useQuery({
    queryKey: ['groups', { page, pageSize, search }],
    queryFn: () => api.groups.getGroups({ page, pageSize, search: search || undefined }),
    placeholderData: keepPreviousData,
  });

  const remove = useMutation({
    mutationFn: (group: GroupListItem) => api.groups.deleteGroup(group.id),
    onSuccess: () => {
      notifications.show({ message: 'Group deleted', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['groups'] });
      setPendingDelete(null);
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const columns: Column<GroupListItem>[] = [
    {
      key: 'group',
      header: 'Group',
      placeholder: <IdentityPlaceholder size={36} />,
      render: (group) => (
        <Group gap="sm" wrap="nowrap">
          <ThemeIcon color="blue" radius="md" size={36} variant="light">
            <Icon name="users-round" size={18} />
          </ThemeIcon>
          <Box style={{ minWidth: 0 }}>
            <Text fw={600} size="sm">{group.name}</Text>
            {group.description && <Text c="dimmed" size="xs" lineClamp={1}>{group.description}</Text>}
          </Box>
        </Group>
      ),
    },
    {
      key: 'members',
      header: 'Members',
      align: 'right',
      render: (group) => group.memberCount == null
        ? <Anchor component={Link} {...rowLink(group)} size="sm" py="sm" aria-label={`View members of ${group.name}`}>View members</Anchor>
        : <Text size="sm">{group.memberCount}</Text>,
    },
    {
      key: 'mappings',
      header: 'Mappings',
      align: 'right',
      render: (group) => group.mappingCount == null
        ? <Anchor component={Link} {...rowLink(group, 'mappings')} size="sm" py="sm" aria-label={`View mappings of ${group.name}`}>View mappings</Anchor>
        : <Text c="dimmed" size="sm">{group.mappingCount}</Text>,
    },
    {
      key: 'actions',
      header: '',
      align: 'right',
      width: 48,
      render: (group) => (
        <RowMenu
          label={`Row actions for ${group.name}`}
          items={[
            { label: 'Delete group', icon: 'trash-2', danger: true, disabled: !canDelete, onClick: () => setPendingDelete(group) },
          ]}
        />
      ),
    },
  ];

  return (
    <div>
      <PageHeader title="Groups" />

      <FilterToolbar
        noun="groups"
        search={search}
        onSearch={(value) => { setSearch(value); setPage(1); }}
        rows={pageSize}
        onRows={changePageSize}
        count={query.data?.totalCount}
      />
      {canWrite && <Button mb="md" leftSection={<Icon name="plus" size={16} />} onClick={createControls.open}>
        Create group
      </Button>}

      <PagedTable
        query={query}
        page={page}
        pageSize={pageSize}
        onPageChange={setPage}
        columns={columns}
        rowLabel={(group) => `Open ${group.name}`}
        focusRowKey={focusRowKey}
        rowLink={rowLink}
        emptyIcon="users-round"
        emptyTitle="No groups"
      />

      {createOpened && <CreateGroupModal onClose={createControls.close} />}
      <ConfirmModal
        opened={pendingDelete !== null}
        title="Delete group"
        message={`Delete ${pendingDelete?.name ?? 'this group'}? Members keep their individual roles.`}
        confirmLabel="Delete group"
        loading={remove.isPending}
        onConfirm={() => pendingDelete && remove.mutate(pendingDelete)}
        onClose={() => setPendingDelete(null)}
      />
    </div>
  );
}

function CreateGroupModal({ onClose }: { onClose: () => void }) {
  const queryClient = useQueryClient();
  const form = useForm({
    initialValues: { name: '', description: '' },
    validate: { name: (value) => (value.trim() ? null : 'Required') },
  });

  const mutation = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.groups.createGroup({ name: values.name, description: values.description || null }),
    onSuccess: (group) => {
      notifications.show({ message: `Created ${group.name}`, color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['groups'] });
      onClose();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const draft = useDraftDismissal(form.isDirty(), onClose, 'Discard group draft?');
  return (
    <Modal opened {...draft.modal} title="Create group" centered>
      <form onSubmit={form.onSubmit((values) => mutation.mutate(values))}>
        <Stack gap="md">
          <TextInput data-autofocus label="Group name" placeholder="Platform Engineering" required {...form.getInputProps('name')} />
          <Textarea label="Description" placeholder="Engineers who build and operate the platform." autosize minRows={2} {...form.getInputProps('description')} />
          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" onClick={draft.modal.onClose}>Cancel</Button>
            <Button type="submit" loading={mutation.isPending}>Create group</Button>
          </Group>
        </Stack>
      </form>
      {draft.confirmation}
    </Modal>
  );
}
