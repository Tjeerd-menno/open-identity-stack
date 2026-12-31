import { ApprovalFreshness } from '@/components/ApprovalFreshness';
import { Button, Checkbox, Group, Stack, Text, TextInput } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { useMutation, useQueries, useQuery, useQueryClient, type UseQueryResult } from '@tanstack/react-query';
import { useEffect, useRef, useState, type RefObject } from 'react';
import type { Group as GroupModel, GroupMember, UserGroup, UserListItem } from '@openidentitystack/admin-api-client';
import { RowPlaceholders } from '@/components/Loading';
import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { ErrorState } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { SEARCH_DEBOUNCE_MS } from '@/lib/useDebouncedSearch';

type Props = { group: GroupModel; completeMembers?: GroupMember[]; invalidateMembers: () => void; onClose: () => void };

function useAddMembers({ group, invalidateMembers, onClose }: Props, setSelected: (members: UserListItem[]) => void) {
  const queryClient = useQueryClient();
  return useMutation({
    // Each addition may open an approval dialog. Wait for it before requesting the next.
    mutationFn: async (members: UserListItem[]) => {
      const failures = new Map<string, string>();
      const addOne = async (id: string) => {
        try {
          await api.groups.addMemberToGroup(group.id, id);
        } catch (error) {
          failures.set(id, getApiErrorMessage(error));
        }
      };
      await members.reduce((queue, member) => queue.then(() => addOne(member.id)), Promise.resolve());
      return failures;
    },
    onSuccess: (failures, members) => {
      const count = members.length - failures.size;
      if (count) {
        notifications.show({ message: count === 1 ? 'Member added' : `${count} members added`, color: 'green' });
        invalidateMembers();
        for (const member of members) {
          if (!failures.has(member.id)) void queryClient.invalidateQueries({ queryKey: ['user', member.id, 'groups'] });
        }
      }
      if (!failures.size) onClose();
      else setSelected(members.filter(member => failures.has(member.id)));
    },
  });
}

function MemberCandidate({ user, existing, check, selected, disabled, error, onChange }: {
  user: UserListItem;
  existing?: boolean;
  check?: UseQueryResult<UserGroup[]>;
  selected: boolean;
  disabled: boolean;
  error?: string;
  onChange: (checked: boolean) => void;
}) {
  const checking = check?.isFetching || check?.isPending;
  return <Stack gap={4}>
    <Checkbox p={4} aria-label={`${existing ? 'Already a member' : 'Add'} ${user.displayName} (${user.email})`}
      description={existing ? 'Already a member' : checking ? 'Checking membership…' : undefined}
      label={<>
        <Text component="span" display="block" fw={600} size="sm">{user.displayName}</Text>
        <Text component="span" display="block" c="dimmed" size="xs">{user.email}</Text>
      </>}
      styles={{ label: { minHeight: 44 }, labelWrapper: { minWidth: 0 } }}
      checked={selected}
      disabled={disabled || checking || check?.isError || existing}
      error={check?.isError ? 'Could not verify membership.' : error}
      onChange={event => onChange(event.currentTarget.checked)} />
    {check?.isError && <Button variant="default" loading={check.isFetching} onClick={() => void check.refetch()}>
      Retry membership check
    </Button>}
  </Stack>;
}

function MemberSearch({ group, completeMembers, selected, setSelected, searchInput, draft, setDraft, page, setPage }: {
  group: GroupModel; completeMembers?: GroupMember[];
  selected: UserListItem[]; setSelected: (members: UserListItem[]) => void;
  searchInput: RefObject<HTMLInputElement | null>;
  draft: string; setDraft: (value: string) => void; page: number; setPage: (page: number) => void;
}) {
  const [search] = useDebouncedValue(draft, SEARCH_DEBOUNCE_MS);
  const users = useQuery({
    queryKey: ['users', 'picker', search, page],
    queryFn: () => api.users.getUsers({ page, pageSize: 8, search: search || undefined }),
    enabled: draft === search,
  });
  // For large groups, bound the membership checks to one page of candidates.
  const memberships = useQueries({
    queries: completeMembers ? [] : (users.data?.items ?? []).map(user => ({
      queryKey: ['user', user.id, 'groups'],
      queryFn: () => api.users.getUserGroups(user.id),
    })),
  });

  const stale = draft !== search || users.isFetching || users.isError;
  const pages = users.data && users.data.totalPages > 1 ? users.data : null;
  return <>
    <TextInput ref={searchInput} label="Search users" value={draft} onChange={event => {
      setPage(1);
      setDraft(event.currentTarget.value);
    }} />
    {pages && <Text size="sm" role="status">
      {pages.totalCount} users · Page {page} of {pages.totalPages}. Search to narrow the list.
    </Text>}
    <Stack gap="xs" mah="45vh" style={{ overflowY: 'auto' }} aria-busy={users.isFetching}>
      {users.isLoading && <RowPlaceholders rows={4} columns={1} height={44} />}
      {users.isError && <ErrorState message={getApiErrorMessage(users.error)} onRetry={() => void users.refetch()} />}
      {users.isSuccess && !users.data.items.length && <Text size="sm" c="dimmed">No users match your search.</Text>}
      {users.data?.items.map((user, index) => {
        const check = memberships[index];
        const existing = completeMembers?.some(member => member.userId === user.id)
          ?? check?.data?.some(item => item.id === group.id);
        return <MemberCandidate key={user.id} user={user} existing={existing} check={check}
          selected={selected.some(member => member.id === user.id)}
          disabled={stale}
          onChange={checked => setSelected(checked ? [...selected, user] : selected.filter(member => member.id !== user.id))} />;
      })}
    </Stack>
    {pages && <Group gap="xs">
      <Button mih={44} variant="default" disabled={stale || page === 1} onClick={() => setPage(page - 1)}>Previous page</Button>
      <Button mih={44} variant="default" disabled={stale || page >= pages.totalPages} onClick={() => setPage(page + 1)}>Next page</Button>
    </Group>}
  </>;
}

export function AddMembersModal(props: Props) {
  const { group, completeMembers, onClose } = props;
  const [draft, setDraft] = useState('');
  const [selected, setSelected] = useState<UserListItem[]>([]);
  const [reviewing, setReviewing] = useState(false);
  const [page, setPage] = useState(1);
  const summary = useRef<HTMLParagraphElement>(null);
  const searchInput = useRef<HTMLInputElement>(null);
  const list = useRef<HTMLDivElement>(null);
  const add = useAddMembers(props, setSelected);
  const count = selected.length;
  const uncheck = (user: UserListItem, index: number) => {
    setSelected(selected.filter(member => member.id !== user.id));
    if (count === 1) {
      setReviewing(false);
      requestAnimationFrame(() => searchInput.current?.focus());
    } else {
      const boxes = list.current?.querySelectorAll<HTMLInputElement>('input[type=checkbox]');
      (boxes?.[index + 1] ?? boxes?.[index - 1])?.focus();
    }
  };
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
        {reviewing ? <>
          <Text ref={summary} tabIndex={-1} size="sm" role={add.data?.size ? 'alert' : 'status'}>
            {add.data?.size ? 'Only unsuccessful additions are listed. Uncheck anyone you don’t want to retry.'
              : 'These users will receive access granted through this group.'}
          </Text>
          <Stack ref={list} gap="xs" mah="45vh" style={{ overflowY: 'auto' }} aria-busy={add.isPending}>
            {selected.map((user, index) => <MemberCandidate key={user.id} user={user} selected
              disabled={add.isPending} error={add.data?.get(user.id)} onChange={() => uncheck(user, index)} />)}
          </Stack>
        </> : <MemberSearch group={group} completeMembers={completeMembers} selected={selected} setSelected={setSelected}
          searchInput={searchInput} draft={draft} setDraft={setDraft} page={page} setPage={setPage} />}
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
