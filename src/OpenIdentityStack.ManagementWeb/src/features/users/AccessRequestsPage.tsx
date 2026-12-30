import { Alert, Anchor, Button, Group, Skeleton, Stack, Text, TextInput, Title } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useLocation, useNavigate } from 'react-router';
import { useEffect, useId, useRef, useState } from 'react';
import { ErrorState, PageHeader, SectionCard } from '@/components/primitives';
import { ApprovalFreshness } from '@/components/ApprovalFreshness';
import { PermissionList } from '@/features/roles/PermissionList';
import { useApprovalWindow } from '@/components/approval-context';
import { api, getApiErrorMessage } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { useAuth } from '@/lib/auth-context';
import { auditLogsRead, rolesRead, usersRead } from '@/lib/generated-permissions';
import { hasEveryPermission, hasPermission } from '@/lib/permissions';

type Decision = { item: Awaited<ReturnType<typeof api.users.getAccessRequests>>[number]; decision: 'approve' | 'deny'; index: number };

function requestLabel(item: Decision['item']) {
  return `${item.role} for ${item.email}, ${item.durationMinutes} minutes`;
}

function RoleInspection({ item, opened, toggle }: { item: Decision['item']; opened: boolean; toggle: () => void }) {
  const { roleId } = item;
  const id = useId();
  const role = useQuery({ queryKey: ['role', roleId], queryFn: () => api.roles.getRole(roleId), enabled: opened });
  const trigger = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (!opened) return;
    const frame = requestAnimationFrame(() => {
      const card = trigger.current?.closest('section');
      if (!card) return;
      const padding = parseFloat(getComputedStyle(document.documentElement).scrollPaddingTop) || 0;
      const margin = parseFloat(getComputedStyle(card).scrollMarginTop) || 0;
      if (card.offsetHeight + padding + margin <= window.innerHeight) card.scrollIntoView({ block: 'nearest' });
      else trigger.current?.scrollIntoView({ block: 'start' });
    });
    return () => cancelAnimationFrame(frame);
  }, [opened, role.data, role.isError]);
  return <Stack gap="xs" align="start">
    <Button ref={trigger} mih={44} variant="subtle" aria-expanded={opened} aria-controls={opened ? id : undefined}
      aria-label={`${opened ? 'Hide' : 'Inspect'} role permissions for ${item.email}`}
      onClick={toggle}>
      {opened ? 'Hide role permissions' : 'Inspect role permissions'}
    </Button>
    {opened && <Stack id={id} role="group" aria-labelledby={`${id}-title`} gap={4} maw="100%">
      <Title order={3} id={`${id}-title`} size="sm">{item.role} permissions for {item.email}</Title>
      {role.isError
      ? <ErrorState title="Permissions unavailable" message={getApiErrorMessage(role.error)} onRetry={() => void role.refetch()} />
      : role.data ? <PermissionList permissions={role.data.permissions} />
        : <Text size="sm" role="status">Loading permissions…</Text>}
    </Stack>}
  </Stack>;
}

export default function AccessRequestsPage() {
  const cache = useQueryClient();
  const location = useLocation();
  const navigate = useNavigate();
  const [returnTo] = useState(() => location.state?.directory?.fromAccessRequests ? location.state.directory
    : { rowId: new URLSearchParams(location.search).get('request') });
  const [activeRequest, setActiveRequest] = useState<string>();
  const [search, setSearch] = useState<string>(returnTo.search ?? '');
  const [inspected, setInspected] = useState<string | null>(returnTo?.inspected ? returnTo.rowId : null);
  const { permissions } = useAuth();
  const { approval, timeLeft } = useApprovalWindow();
  const windowRef = useRef<HTMLDivElement>(null);
  const decisionFocused = useRef(false);
  useEffect(() => {
    if (!timeLeft && decisionFocused.current) {
      windowRef.current?.querySelector('button')?.focus({ preventScroll: true });
      decisionFocused.current = false;
    }
  }, [timeLeft]);
  const queue = useQuery({
    queryKey: ['access-requests'],
    queryFn: api.users.getAccessRequests,
    refetchInterval: 60_000,
  });
  const review = useMutation({
    mutationFn: ({ item, decision }: Decision) => api.users.reviewAccessRequest(item.id, decision, {
      email: item.email, role: item.role, durationMinutes: item.durationMinutes, roleId: item.roleId, justification: item.justification,
    }),
    onSuccess: (_, { item }) => {
      void cache.invalidateQueries({ queryKey: ['user', item.userId, 'roles'] });
      void cache.invalidateQueries({ queryKey: ['identity-health'] });
      void cache.invalidateQueries({ queryKey: ['audit-entries'] });
      void cache.invalidateQueries({ queryKey: ['overview', 'audit'] });
    },
    onSettled: () => cache.invalidateQueries({ queryKey: ['access-requests'] }),
  });
  const completed = review.isSuccess ? review.variables : undefined;
  const approved = completed?.decision === 'approve' ? completed.item : undefined;
  const result = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (review.isSuccess || review.isError) result.current?.focus();
  }, [review.isSuccess, review.isError]);
  const canCheckRoles = hasEveryPermission(permissions, [usersRead, rolesRead]);
  const roles = useQuery({
    queryKey: ['user', approved?.userId, 'roles'],
    queryFn: () => api.users.getUserRoles(approved!.userId),
    enabled: !!approved && canCheckRoles,
  });
  const expiry = roles.data?.find(role => role.id === approved?.roleId)?.assignedUntil;
  const checking = approved && canCheckRoles && roles.isFetching;
  const unverified = approved && !checking && (!canCheckRoles || roles.isError || !expiry);

  const allPending = queue.data?.filter(item => item.id !== completed?.item.id) ?? [];
  const term = search.trim().toLowerCase();
  const pending = term ? allPending.filter(item =>
    item.email.toLowerCase().includes(term) || item.role.toLowerCase().includes(term)) : allPending;
  const position = Math.min(review.variables?.index ?? 0, pending.length);
  const next = pending.find((item, index) => !item.isOwn && index >= position) ?? pending.find(item => !item.isOwn);
  const nextRequest = useRef<HTMLAnchorElement>(null);
  const refresh = useRef<HTMLButtonElement>(null);
  const restored = useRef(false);
  useEffect(() => {
    if (!returnTo.rowId || restored.current || queue.isFetching || queue.error) return;
    restored.current = true;
    const target = document.getElementById(`request-${returnTo.rowId}`) ?? refresh.current;
    target?.focus({ preventScroll: true });
    target?.scrollIntoView({ block: 'start' });
  }, [returnTo, queue.isFetching, queue.error]);

  async function openUser(item: Decision['item']) {
    const state = { directory: { fromAccessRequests: true, rowId: item.id, inspected: inspected === item.id, search } };
    await navigate(location.pathname + location.search, { replace: true, state });
    await navigate(`/users/${item.userId}`, { state });
  }
  const unconfirmed = review.isError && 'errorCode' in review.error
    && review.error.errorCode === 'Forbidden.AdministrativeApproval.AcknowledgementRequired';
  const receipt = review.isError ? <Alert key="error" color={unconfirmed ? 'gray' : 'red'}
      role={unconfirmed ? 'status' : 'alert'} ref={result} tabIndex={-1}
      title={unconfirmed ? 'Decision not confirmed' : 'Decision failed'}>
      <Text size="sm" style={{ overflowWrap: 'anywhere' }}>{requestLabel(review.variables.item)}</Text>
      {unconfirmed ? 'No access was changed.' : getApiErrorMessage(review.error)}
    </Alert> : completed && <Alert key="result" color={unverified ? 'orange' : checking ? 'blue' : 'teal'}
      role={unverified ? 'alert' : 'status'} ref={result} tabIndex={-1}
      title={!approved ? 'Request denied' : checking ? 'Access granted. Checking expiry…'
        : unverified ? 'Access granted. Expiry still needs verification.' : 'Temporary access granted'}>
      <Text size="sm" style={{ overflowWrap: 'anywhere' }}>{completed.item.email} · {completed.item.role}</Text>
      {approved && canCheckRoles && !checking && !unverified && <Text size="sm">Expires {formatDateTime(expiry)}</Text>}
      <Group gap="sm">
        {approved && canCheckRoles && !roles.isPending && (roles.isError || !expiry) && <>
          <Button size="sm" mih={44} loading={roles.isFetching} onClick={() => void roles.refetch()}>Retry expiry check</Button>
          <Anchor component={Link} size="sm" py="sm" to={`/users/${approved.userId}?tab=roles`}>View user’s roles</Anchor>
        </>}
        {hasPermission(permissions, auditLogsRead) && <Anchor component={Link} size="sm" py="sm"
          to={`/audit-entries?entityId=${encodeURIComponent(completed.item.id)}`}>View request audit</Anchor>}
        {next && !queue.error && <Button variant="default" mih={44} onClick={() => {
          nextRequest.current?.focus();
          nextRequest.current?.scrollIntoView?.({ block: 'center' });
        }}>
          Next request
        </Button>}
      </Group>
    </Alert>;
  const rows = pending.map((item, index) => (
      <SectionCard key={item.id}>
        <Stack component="section" aria-label={requestLabel(item)} gap="xs" style={{ overflowWrap: 'anywhere' }}
          onFocusCapture={() => setActiveRequest(item.id)} onPointerDown={() => setActiveRequest(item.id)}>
          <Group gap="xs">
            <Title order={2} size="lg">
              <Anchor id={`request-${item.id}`} ref={item === next ? nextRequest : undefined} component={Link}
                aria-keyshortcuts={pending.length > 1 ? 'ArrowUp ArrowDown' : undefined}
                aria-describedby={pending.length > 1 ? 'request-navigation' : undefined}
                onKeyDown={event => {
                  if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
                  const step = event.key === 'ArrowDown' ? 1 : event.key === 'ArrowUp' ? -1 : 0;
                  const target = step && pending[index + step];
                  if (!target) return;
                  event.preventDefault();
                  const link = document.getElementById(`request-${target.id}`);
                  link?.focus({ preventScroll: true });
                  link?.closest('section')?.scrollIntoView?.({ block: 'start' });
                }}
                to={`/users/${item.userId}`} inherit onClick={event => {
                  if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
                  event.preventDefault();
                  void openUser(item);
                }}>{item.email}</Anchor>
            </Title>
            <Text fw={600}>{item.role} · {item.durationMinutes} minutes</Text>
            <Text size="sm" c="dimmed">Requested {formatDateTime(item.requestedAt)}</Text>
          </Group>
          <Text maw="70ch" style={{ textWrap: 'pretty' }}><Text span c="dimmed">Reason</Text>{' '}<bdi>{item.justification}</bdi></Text>
          {hasPermission(permissions, rolesRead) && <RoleInspection item={item} opened={inspected === item.id}
            toggle={() => setInspected(inspected === item.id ? null : item.id)} />}
          {item.isOwn ? <Text size="sm">Another administrator must review your request.</Text> :
            approval?.authenticatedAt != null && !timeLeft && !review.isPending ? null :
              <Group gap="sm" className="mw-review-actions" onFocus={() => { decisionFocused.current = true; }}
                onBlur={() => { decisionFocused.current = false; }}>
                {(['deny', 'approve'] as const).map(decision => {
                  const pendingDecision = review.isPending && review.variables.item.id === item.id && review.variables.decision === decision;
                  const reviewing = pendingDecision && approval?.reviewingRequest === item.id;
                  return <Button key={decision} mih={44} variant={decision === 'approve' ? 'filled' : 'outline'}
                    aria-label={`${reviewing ? 'Reviewing' : decision === 'approve' ? 'Review approval of' : 'Deny'} ${requestLabel(item)}`}
                    color={decision === 'approve' ? 'blue' : 'red'}
                    disabled={review.isPending || !!queue.error}
                    loading={pendingDecision && !reviewing}
                    onClick={() => review.mutate({ item, decision, index })}>
                    {reviewing ? 'Reviewing…' : decision === 'approve' ? 'Review approval' : 'Deny'}
                  </Button>;
                })}
              </Group>}
        </Stack>
      </SectionCard>
    ));
  if (receipt) rows.splice(position, 0, receipt);
  return <Stack gap="md">
    <PageHeader title="Access requests" description="Access starts on approval and expires automatically. After five minutes, sign in again to approve or deny requests."
      actions={<>
        <Text size="sm" aria-live="polite">{queue.data && !queue.error && `${term ? pending.length + ' of ' : ''}${allPending.length} pending · `}
          {queue.isFetching ? 'Refreshing…' : 'Refreshes every minute'}
        </Text>
        <Button ref={refresh} variant="default" loading={queue.isFetching} onClick={() => void queue.refetch()}>Refresh</Button>
      </>} />
    {(allPending.length > 3 || search) && <TextInput type="search" aria-label="Search requests by email or role"
      placeholder="Search by email or role" value={search} onChange={event => setSearch(event.currentTarget.value)} />}
    {pending.length > 1 && <Text id="request-navigation" size="sm" c="dimmed">On requester emails, use ↑ or ↓ to move.</Text>}
    {approval && pending.some(item => !item.isOwn) && (
      <div ref={windowRef} className="mw-approval-window" aria-live="polite">
        {timeLeft ? <Text size="sm">Approval sign-in · {timeLeft}</Text> : <ApprovalFreshness review
          requestId={pending.find(item => item.id === activeRequest)?.id} />}
      </div>
    )}
    {queue.isLoading && <SectionCard><Stack aria-busy gap="sm">
      <Skeleton height={22} width={160} /><Skeleton height={20} width={210} />
      <Skeleton height={24} width={190} /><Skeleton height={18} width={150} /><Skeleton height={24} width="70%" />
      <Group justify="space-between"><Skeleton height={18} width={140} /><Skeleton height={36} width={220} /></Group>
    </Stack></SectionCard>}
    {queue.error && <Alert color="red" title="Could not refresh requests">{getApiErrorMessage(queue.error)}</Alert>}
    {rows}
    {queue.data && !queue.error && !pending.length && <Text c="dimmed">
      {allPending.length ? 'No requests match your search.' : 'No pending requests.'}
    </Text>}
  </Stack>;
}
