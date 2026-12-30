import { ApprovalFreshness } from '@/components/ApprovalFreshness';
import { Button, Checkbox, Group, Stack, Text, TextInput } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { useMutation, useQueries, useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import type { Group as GroupModel, GroupMember, UserListItem } from '@openidentitystack/admin-api-client';
import { RowPlaceholders } from '@/components/Loading';
import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { ErrorState } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { SEARCH_DEBOUNCE_MS } from '@/lib/useDebouncedSearch';

type Props = { group: GroupModel; completeMembers?: GroupMember[]; onAdded: () => void; onClose: () => void };

export function AddMembersModal({ group, completeMembers, onAdded, onClose }: Props) {
  const [draft, setDraft] = useState('');
  const [search] = useDebouncedValue(draft, SEARCH_DEBOUNCE_MS);
  const [selected, setSelected] = useState<UserListItem[]>([]);
  const [reviewing, setReviewing] = useState(false);
  const [page, setPage] = useState(1);
  const summary = useRef<HTMLParagraphElement>(null);
  const searchInput = useRef<HTMLInputElement>(null);
  const list = useRef<HTMLDivElement>(null);
  const users = useQuery({
    queryKey: ['users', 'picker', search, page],
    queryFn: () => api.users.getUsers({ page, pageSize: 8, search: search || undefined }),
    enabled: !reviewing && draft === search,
  });
  // For large groups, bound the membership checks to one page of candidates.
  const memberships = useQueries({
    queries: completeMembers || reviewing ? [] : (users.data?.items ?? []).map(user => ({
      queryKey: ['user', user.id, 'groups'],
      queryFn: () => api.users.getUserGroups(user.id),
    })),
  });

  const add = useMutation({
    mutationFn: async (members: UserListItem[]) => {
      const failures = new Map<string, string>();
      // Submit separately so each person still goes through the normal permission and approval flow.
      for (const member of members) {
        try {
          await api.groups.addMemberToGroup(group.id, member.id);
        } catch (error) {
          failures.set(member.id, getApiErrorMessage(error));
        }
      }
      return failures;
    },
    onSuccess: (failures, members) => {
      const count = members.length - failures.size;
      if (count) {
        notifications.show({ message: count === 1 ? 'Member added' : `${count} members added`, color: 'green' });
        onAdded();
      }
      if (!failures.size) onClose();
      else setSelected(members.filter(member => failures.has(member.id)));
    },
  });
  const stale = draft !== search || users.isFetching || users.isError;
  const candidates = reviewing ? selected : users.data?.items ?? [];
  const count = selected.length;
  const dismissal = useDraftDismissal(count > 0, onClose, 'Discard selected members?');
  useEffect(() => {
    if (reviewing) summary.current?.focus();
  }, [reviewing, add.data]);
  return (
    <Modal opened {...dismissal.modal} title={reviewing ? 'Review new members' : 'Add members'} centered onClose={() => {
      if (add.isPending) return;
      // A backdrop click can blur the only focus target before the discard prompt opens.
      if (count && document.activeElement === document.body) (summary.current ?? searchInput.current)?.focus();
      dismissal.modal.onClose();
    }}>
      <Stack gap="sm" style={{ overflowWrap: 'anywhere' }}>
        <Text fw={600}>{group.name}</Text>
        {!add.isPending && <ApprovalFreshness />}
        {reviewing ? <Text ref={summary} tabIndex={-1} size="sm" role={add.data?.size ? 'alert' : 'status'}>
          {add.data?.size ? 'Only unsuccessful additions are listed. Uncheck anyone you don’t want to retry.'
            : 'These users will receive access granted through this group.'}
        </Text> : <TextInput ref={searchInput} label="Search users" value={draft} onChange={event => {
          setPage(1);
          setDraft(event.currentTarget.value);
        }} />}
        {!reviewing && users.data && users.data.totalPages > 1 && <Text size="sm" role="status">
          {users.data.totalCount} users · Page {page} of {users.data.totalPages}. Search to narrow the list.
        </Text>}
        <Stack ref={list} gap="xs" mah="45vh" style={{ overflowY: 'auto' }} aria-busy={reviewing ? add.isPending : users.isFetching}>
          {!reviewing && users.isLoading && <RowPlaceholders rows={4} columns={1} height={44} />}
          {!reviewing && users.isError && <ErrorState message={getApiErrorMessage(users.error)} onRetry={() => void users.refetch()} />}
          {!reviewing && users.isSuccess && !candidates.length && <Text size="sm" c="dimmed">No users match your search.</Text>}
          {candidates.map((user, index) => {
            const check = memberships[index];
            const existing = !reviewing && (completeMembers?.some(member => member.userId === user.id)
              ?? check?.data?.some(item => item.id === group.id));
            const checking = check?.isFetching || check?.isPending;
            return <Stack gap={4} key={user.id}>
              <Checkbox p={4} aria-label={`${existing ? 'Already a member' : 'Add'} ${user.displayName} (${user.email})`}
                description={existing ? 'Already a member' : checking ? 'Checking membership…' : undefined}
                label={<>
                  <Text component="span" display="block" fw={600} size="sm">{user.displayName}</Text>
                  <Text component="span" display="block" c="dimmed" size="xs">{user.email}</Text>
                </>}
                styles={{ label: { minHeight: 44 }, labelWrapper: { minWidth: 0 } }}
                checked={selected.some(member => member.id === user.id)}
                disabled={reviewing ? add.isPending : stale || checking || check?.isError || existing}
                error={check?.isError ? 'Could not verify membership.' : reviewing && add.data?.get(user.id)}
                onChange={event => {
                  if (event.currentTarget.checked) setSelected([...selected, user]);
                  else {
                    setSelected(selected.filter(member => member.id !== user.id));
                    if (!reviewing) return;
                    if (count === 1) {
                      setReviewing(false);
                      requestAnimationFrame(() => searchInput.current?.focus());
                    } else {
                      const boxes = list.current?.querySelectorAll<HTMLInputElement>('input[type=checkbox]');
                      (boxes?.[index + 1] ?? boxes?.[index - 1])?.focus();
                    }
                  }
                }} />
              {check?.isError && <Button variant="default" loading={check.isFetching} onClick={() => void check.refetch()}>
                Retry membership check
              </Button>}
            </Stack>;
          })}
        </Stack>
        {!reviewing && users.data && users.data.totalPages > 1 && <Group gap="xs">
          <Button mih={44} variant="default" disabled={stale || page === 1} onClick={() => setPage(page - 1)}>Previous page</Button>
          <Button mih={44} variant="default" disabled={stale || page >= users.data.totalPages} onClick={() => setPage(page + 1)}>Next page</Button>
        </Group>}
        <Group justify="flex-end" gap="xs">
          <Button mih={44} variant="default" disabled={add.isPending} onClick={() => {
            if (!reviewing) return dismissal.modal.onClose();
            add.reset();
            setReviewing(false);
          }}>{reviewing ? 'Back' : 'Cancel'}</Button>
          {reviewing
            ? <Button mih={44} loading={add.isPending} onClick={() => add.mutate(selected)}>
              {add.data?.size ? `Retry (${count})` : count === 1 ? 'Add member' : `Add ${count} members`}
            </Button>
            : <Button mih={44} disabled={!count} onClick={() => { add.reset(); setReviewing(true); }}>Review ({count})</Button>}
        </Group>
      </Stack>
      {dismissal.confirmation}
    </Modal>
  );
}
