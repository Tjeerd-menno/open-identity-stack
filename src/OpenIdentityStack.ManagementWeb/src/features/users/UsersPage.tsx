import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { Avatar, Box, Button, Group, PasswordInput, Stack, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useDirectory } from '@/lib/useDirectory';
import type { UserListItem } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { IdentityPlaceholder, type Column } from '@/components/DataTable';
import { FilterToolbar } from '@/components/FilterToolbar';
import { PagedTable } from '@/components/ListControls';
import { RowMenu } from '@/components/RowMenu';
import { ConfirmModal } from '@/components/ConfirmModal';
import { DisableUserModal } from './DisableUserModal';
import { PageHeader, StatusBadge } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { usersDelete, usersDisable, usersRead, usersWrite } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { formatRelativeTime, getInitials } from '@/lib/format';

export function UsersPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const canWrite = hasPermission(auth.permissions, usersWrite);
  const canDisable = hasPermission(auth.permissions, usersDisable);
  const canDelete = hasPermission(auth.permissions, usersDelete);
  const { search, setSearch, page, setPage, pageSize,
    changePageSize, focusRowKey, rowLink } = useDirectory();
  const canInvite = canWrite && hasPermission(auth.permissions, usersRead);
  const [inviteOpened, inviteControls] = useDisclosure(false);
  const [createOpened, createControls] = useDisclosure(false);
  const [pendingDelete, setPendingDelete] = useState<UserListItem | null>(null);

  const query = useQuery({
    queryKey: ['users', { page, pageSize, search }],
    queryFn: () => api.users.getUsers({ page, pageSize, search: search || undefined }),
    placeholderData: keepPreviousData,
  });

  const deletionIdentities = useQuery({
    queryKey: ['user', pendingDelete?.id, 'identities'],
    queryFn: () => api.users.getUserUpstreamIdentities(pendingDelete!.id),
    enabled: pendingDelete !== null,
  });
  const retainsQuarantine = deletionIdentities.data?.some((identity) => identity.isQuarantined !== false) ?? false;
  const deletionStatus = getDeletionStatus({
    isError: deletionIdentities.isError,
    isSuccess: deletionIdentities.isSuccess,
    isFetching: deletionIdentities.isFetching,
    retainsQuarantine,
    userName: pendingDelete?.displayName,
  });

  const [pendingDisable, setPendingDisable] = useState<UserListItem | null>(null);
  const enable = useMutation({
    mutationFn: (id: string) => api.users.enableUser(id),
    onSuccess: () => {
      notifications.show({ message: 'User status updated', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['users'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const deleteUser = useMutation({
    mutationFn: (user: UserListItem) => api.users.deleteUser(user.id),
    onSuccess: () => {
      notifications.show({ message: 'User deleted', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['users'] });
      setPendingDelete(null);
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const columns = createUserColumns({
    canWrite,
    canDisable,
    canDelete,
    onSetStatus: (user) => user.status === 'Disabled' ? enable.mutate(user.id) : setPendingDisable(user),
    onDelete: setPendingDelete,
  });

  return (
    <div>
      <PageHeader title="Users" />

      <FilterToolbar
        noun="users"
        search={search}
        onSearch={(value) => {
          setSearch(value);
          setPage(1);
        }}
        rows={pageSize}
        onRows={changePageSize}
        count={query.data?.totalCount}
      />

      {canWrite && <Group gap="xs" mb="md" align="start">
        {canInvite && <Button mih={44} onClick={inviteControls.open}>Send invitation</Button>}
        <Stack align="start" gap={4} maw="100%">
          <Button variant={canInvite ? 'default' : 'filled'} leftSection={<Icon name="user-plus" size={16} />} onClick={createControls.open}
            aria-describedby="initial-password-note" maw="100%" mih={44} h="auto" py="xs" styles={{ label: { whiteSpace: 'normal', lineHeight: 1.4 } }}>
            Create with a password
          </Button>
          <Text id="initial-password-note" size="sm" c="dimmed">No password change required at first sign-in.</Text>
        </Stack>
      </Group>}

      <PagedTable
        query={query}
        page={page}
        pageSize={pageSize}
        onPageChange={setPage}
        columns={columns}
        rowLabel={(user) => `Open ${user.displayName} (${user.email})`}
        focusRowKey={focusRowKey}
        rowLink={rowLink}
        emptyIcon="users"
        emptyTitle="No users found"
      />

      {inviteOpened && canInvite && <CreateUserModal invite onClose={inviteControls.close} />}
      {createOpened && <CreateUserModal onClose={createControls.close} />}
      {canDisable && pendingDisable && <DisableUserModal user={pendingDisable} onClose={() => setPendingDisable(null)} />}
      <ConfirmModal
        opened={pendingDelete !== null}
        title="Delete user"
        message={deletionStatus.message}
        confirmLabel="Delete user"
        loading={deleteUser.isPending}
        disabled={deletionStatus.blocked}
        onConfirm={() => pendingDelete && !deletionStatus.blocked && deleteUser.mutate(pendingDelete)}
        onClose={() => setPendingDelete(null)}
      />
    </div>
  );
}

function getDeletionStatus({
  isError,
  isSuccess,
  isFetching,
  retainsQuarantine,
  userName,
}: {
  isError: boolean;
  isSuccess: boolean;
  isFetching: boolean;
  retainsQuarantine: boolean;
  userName: string | undefined;
}) {
  const blocked = !isSuccess || isFetching || retainsQuarantine;
  const message = isError
    ? 'Unable to verify identity retention. Close this dialog and try again.'
    : !isSuccess || isFetching
      ? 'Checking identity retention before deletion.'
      : retainsQuarantine
        ? 'Quarantined identity evidence must be retained. This user cannot be deleted until a proof-based disposition is available.'
        : `Permanently delete ${userName ?? 'this user'}? This cannot be undone.`;
  return { blocked, message };
}

function createUserColumns({
  canWrite,
  canDisable,
  canDelete,
  onSetStatus,
  onDelete,
}: {
  canWrite: boolean;
  canDisable: boolean;
  canDelete: boolean;
  onSetStatus: (user: UserListItem) => void;
  onDelete: (user: UserListItem) => void;
}): Column<UserListItem>[] {
  return [
    {
      key: 'user',
      header: 'User',
      width: '38%',
      placeholder: <IdentityPlaceholder size={36} avatar />,
      render: (user) => (
        <Group className="mw-directory-identity" gap="sm" wrap="nowrap">
          <Avatar color="blue" name={user.displayName} size={36} radius="xl">
            {getInitials(user.displayName)}
          </Avatar>
          <Box style={{ minWidth: 0, overflowWrap: 'anywhere' }}>
            <Text fw={600} size="sm">
              {user.displayName}
            </Text>
            <Text className="mw-directory-contact" c="dimmed" size="xs">
              {user.email}
            </Text>
          </Box>
        </Group>
      ),
    },
    { key: 'status', header: 'Status', width: '32%', render: (user) => <StatusBadge status={user.status} /> },
    {
      key: 'created',
      header: 'Created',
      render: (user) => <Text c="dimmed" size="sm">{formatRelativeTime(user.createdAt)}</Text>,
    },
    {
      key: 'actions',
      header: '',
      align: 'right',
      width: 48,
      render: (user) => (
        <RowMenu
          label={`Row actions for ${user.email}`}
          subject={user.email}
          items={[
            {
              label: user.status === 'Disabled' ? 'Enable user' : 'Disable user',
              icon: 'ban',
              disabled: user.status === 'Disabled' ? !canWrite : !canDisable,
              onClick: () => onSetStatus(user),
            },
            { separator: 'delete' },
            { label: 'Delete user', icon: 'trash-2', danger: true, disabled: !canDelete, onClick: () => onDelete(user) },
          ]}
        />
      ),
    },
  ];
}

function CreateUserModal({ onClose, invite = false }: { onClose: () => void; invite?: boolean }) {
  const queryClient = useQueryClient();
  const form = useForm({
    initialValues: { email: '', displayName: '', password: '' },
    validate: {
      email: (value) => (/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(value) ? null : 'Enter a valid email'),
      displayName: (value) => (value.trim().length > 0 ? null : 'Required'),
      password: (value) => (invite || value.length >= 12 ? null : 'Use at least 12 characters'),
    },
  });

  const mutation = useMutation({
    mutationFn: async (values: typeof form.values) => invite
      ? api.users.inviteUser({ displayName: values.displayName, email: values.email })
      : api.users.createUser(values),
    onSuccess: (user) => {
      if ('state' in user) {
        const pending = user.state === 'Pending';
        notifications.show({
          title: pending ? `Invitation queued for ${user.displayName}` : `Invitation for ${user.displayName} · ${user.state}`,
          message: pending ? 'If the email doesn’t arrive, check the spam folder or resend from the user’s profile.'
            : 'Check sign-in setup on the user’s profile before sending another invitation.',
          color: pending ? 'green' : 'orange',
        });
      } else {
        notifications.show({ message: `Created ${user.displayName}`, color: 'green' });
      }
      void queryClient.invalidateQueries({ queryKey: ['users'] });
      onClose();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const draft = useDraftDismissal(form.isDirty(), onClose, invite ? 'Discard invitation draft?' : 'Discard new user draft?');
  return (
    <Modal opened {...draft.modal} title={invite ? 'Invite user' : 'Add user'} centered
      withCloseButton={!mutation.isPending} closeOnEscape={!mutation.isPending && draft.modal.closeOnEscape} closeOnClickOutside={!mutation.isPending}>
      <form onSubmit={form.onSubmit((values) => mutation.mutate(values))}>
        <Stack gap="md">
          <TextInput data-autofocus label="Full name" placeholder="Grace Hopper" required {...form.getInputProps('displayName')} />
          <TextInput
            label="Email"
            type="email"
            placeholder="grace.hopper@example.com"
            leftSection={<Icon name="mail" size={16} />}
            required
            {...form.getInputProps('email')}
          />
          {invite ? <Text size="sm">The account stays inactive until setup is complete. The invitation expires in 24 hours.</Text> : <PasswordInput
            label="Initial password"
            description="Use at least 12 characters. Creating the account does not force a password change at first sign-in."
            required
            {...form.getInputProps('password')}
          />}
          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" disabled={mutation.isPending} onClick={draft.modal.onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={mutation.isPending}>
              {invite ? 'Send invitation' : 'Create user'}
            </Button>
          </Group>
        </Stack>
      </form>
      {draft.confirmation}
    </Modal>
  );
}
