import { Alert, Button, Group, NativeSelect, Pagination, Select, Stack, Table, Text, TextInput } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useSearchParams } from 'react-router';
import { Modal } from '@/components/Modal';
import { PageHeader, SectionCard } from '@/components/primitives';
import { useAccessPicker } from '@/features/applications/use-access-picker';
import { api, getApiErrorMessage } from '@/lib/api';
import type { Evidence, Review, ReviewItem } from '@/lib/access-reviews';
import { useAuth } from '@/lib/auth-context';
import { formatDateTime } from '@/lib/format';
import { applicationsWrite, groupsManageMembers, rolesAssign } from '@/lib/generated-permissions';
import { coordinatorPermissions, hasEveryPermission, hasPermission } from '@/lib/permissions';

const statuses = { undecided: 'Undecided', retained: 'Retained', pending: 'Pending removal', external: 'At source', failed: 'Failed', resolved: 'Resolved' };
const date = (seconds: number) => formatDateTime(new Date(seconds * 1000));

function Reviewer({ picker }: { picker: ReturnType<typeof useAccessPicker> }) {
  const users = useQuery({ queryKey: ['reviewers', picker.term], queryFn: () => api.users.getUsers({ search: picker.term }) });
  return <Select label="Reviewer" placeholder="Leave unassigned" {...picker.input} error={users.isError && getApiErrorMessage(users.error)}
    data={users.data?.items.map(u => ({ value: u.id, label: u.email })) ?? []} />;
}

function Draft({ applicationId, created }: { applicationId: string | null; created: (id: string) => void }) {
  const [scope, setScope] = useState('application');
  const [due, setDue] = useState('');
  const [days, setDays] = useState('0');
  const target = useAccessPicker();
  const reviewer = useAccessPicker();
  const options = useQuery({
    queryKey: ['review-targets', scope, target.term, applicationId],
    queryFn: async () => {
      const params = { search: target.term };
      if (applicationId) {
        const app = await api.applications.getApplication(applicationId);
        return [{ value: app.id, label: app.clientId }];
      }
      if (scope === 'application') return (await api.applications.getApplications(params)).items.map(a => ({ value: a.id, label: a.clientId }));
      if (scope === 'role') return (await api.roles.getRoles(params)).items.filter(r => r.isActive).map(r => ({ value: r.id, label: r.name }));
      return (await api.groups.getGroups(params)).items.map(g => ({ value: g.id, label: g.name }));
    },
  });
  const selected = options.data?.find(o => o.value === (applicationId ?? target.id));
  const create = useMutation({
    mutationFn: () => api.reviews.create({ scope, targetId: selected!.value, dueAt: new Date(due).toISOString(),
      intervalDays: Number(days), reviewerId: reviewer.id ?? null }),
    onSuccess: review => created(review.id),
  });
  return <SectionCard title="New review">
    <form onSubmit={event => { event.preventDefault(); if (selected) create.mutate(); }}>
      <Stack>
        <Group align="end" grow>
          <NativeSelect label="Scope" value={scope} disabled={!!applicationId} onChange={event => { setScope(event.currentTarget.value); target.input.onChange(null, null); target.input.onSearchChange(''); }}>
            <option value="application">Application</option><option value="role">Role</option><option value="group">Group</option>
          </NativeSelect>
          <Select label="Target" {...target.input} value={applicationId ?? target.input.value} disabled={!!applicationId}
            data={options.data ?? []} error={options.isError && getApiErrorMessage(options.error)} />
          <Reviewer picker={reviewer} />
        </Group>
        <Group align="end" grow>
          <TextInput label="Due in local time" type="datetime-local" value={due} required onChange={event => setDue(event.currentTarget.value)} />
          <TextInput label="Repeat every N days in UTC (0 for one time)" type="number" min={0} max={3650} required value={days} onChange={event => setDays(event.currentTarget.value)} />
          <Button type="submit" disabled={!selected || !due || reviewer.searching} loading={create.isPending}>Create draft</Button>
        </Group>
        {create.isError && <Alert color="red">{getApiErrorMessage(create.error)}</Alert>}
      </Stack>
    </form>
  </SectionCard>;
}

function Impact({ title, evidence }: { title: string; evidence: Evidence }) {
  return <Stack gap="xs">
    <Text fw={600}>{title}</Text>
    <Text size="sm">{evidence.principal} · {evidence.principalId}</Text>
    {evidence.paths.map((path, index) => <Text key={index} size="sm">
      {[path.source, path.directory, path.group, path.role, path.expiresAt && 'Expires ' + formatDateTime(path.expiresAt)].filter(Boolean).join(' → ')}
      {path.roleId && evidence.paths.length > 1 && ' · ' + evidence.rolePermissions[path.roleId].join(', ')}
    </Text>)}
    <Text size="sm">Permissions · {evidence.permissions.join(', ') || 'None'}</Text>
    <Text size="sm">Retained through other paths · {evidence.retained.join(', ') || 'None'}</Text>
    {evidence.effects.map((effect, index) => <Text key={index} size="sm">{effect.clientId} · {effect.permission} · grant revision {effect.revision}</Text>)}
    {(evidence.protected || ['scim', 'oidc'].includes(evidence.source)) && <Alert>Remove through the owning system, then verify here.</Alert>}
  </Stack>;
}

function Detail({ review, item, manage, close }: { review: Review; item: ReviewItem; manage: boolean; close: () => void }) {
  const { permissions } = useAuth();
  const reviewer = useAccessPicker();
  const [reason, setReason] = useState('');
  const preview = useQuery({ queryKey: ['reviews', 'preview', review.id, item.id, item.revision],
    queryFn: () => api.reviews.preview(review.id, item.id), enabled: !manage, gcTime: 0 });
  const cache = useQueryClient();
  const action = useMutation({
    mutationFn: (perform: () => Promise<void>) => perform(),
    onSuccess: close,
    onSettled: () => cache.invalidateQueries({ queryKey: ['reviews'] }),
  });
  const writable = review.state === 'open' && item.status === 'undecided';
  const required = item.snapshot.source === 'manual' ? groupsManageMembers : item.snapshot.source === 'application' ? applicationsWrite : rolesAssign;
  const decide = (decision: string) => action.mutate(() => api.reviews.decide(review.id, item, decision, reason.trim()));
  return <Modal opened title={item.snapshot.principal + ' · ' + item.status} size="lg" onClose={close}>
    <Stack>
      <Impact title="At launch" evidence={item.snapshot} />
      {preview.isError && <Alert color="red">{getApiErrorMessage(preview.error)}</Alert>}
      {preview.data?.current && <Impact title="Current access" evidence={preview.data.current} />}
      {preview.data?.stale && <Alert color="yellow">Access changed. Start a new review to reassess this assignment.</Alert>}
      {item.decision && <Text>{item.decision} · {item.reason}</Text>}
      {item.outcome && <Text>{item.outcome}</Text>}
      {manage && writable && <>
        <Reviewer picker={reviewer} />
        <Group>
          <Button disabled={!reviewer.id || action.isPending} onClick={() => action.mutate(() => api.reviews.assign(review.id, item, reviewer.id!))}>Assign reviewer</Button>
          {item.reviewerId && <Button variant="light" disabled={action.isPending} onClick={() => action.mutate(() => api.reviews.assign(review.id, item, null))}>Unassign</Button>}
        </Group>
      </>}
      {!manage && writable && preview.isSuccess && !preview.data.stale && <>
        <Text size="sm">Retaining preserves the current expiry. Revocation requires a separate removal.</Text>
        <TextInput label="Decision reason" required maxLength={500} value={reason} onChange={event => setReason(event.currentTarget.value)} />
        <Group>
          <Button disabled={!reason.trim() || action.isPending} onClick={() => decide('retain')}>Retain</Button>
          <Button color="red" disabled={!reason.trim() || action.isPending} onClick={() => decide('revoke')}>Request removal</Button>
        </Group>
      </>}
      {manage && review.state === 'open' && (item.status === 'external' || (['pending', 'failed'].includes(item.status) && hasPermission(permissions, required))) &&
        <Button loading={action.isPending} onClick={() => action.mutate(() => api.reviews.apply(review.id, item))}>
          {item.status === 'external' ? 'Verify source removal' : 'Approve removal'}
        </Button>}
      {action.isError && <Alert color="red">{getApiErrorMessage(action.error)}</Alert>}
    </Stack>
  </Modal>;
}

function Campaign({ manage, id }: { manage: boolean; id: string }) {
  const cache = useQueryClient();
  const [status, setStatus] = useState('');
  const [page, setPage] = useState(1);
  const [item, setItem] = useState<ReviewItem | null>(null);
  const detail = useQuery({ queryKey: ['reviews', manage, id, page, status], queryFn: () => api.reviews.page(manage, id, page, status), gcTime: 0 });
  const transition = useMutation({
    mutationFn: (action: string) => api.reviews.transition(detail.data!.review, action),
    onSettled: () => cache.invalidateQueries({ queryKey: ['reviews'] }),
  });
  const download = useMutation({
    mutationFn: () => api.reviews.export(id),
    onSuccess: report => {
      const link = document.createElement('a');
      link.href = URL.createObjectURL(new Blob([JSON.stringify(report, null, 2)], { type: 'application/json' }));
      link.download = 'access-review-' + id + '.json';
      link.click();
      URL.revokeObjectURL(link.href);
    },
  });
  if (detail.isError) return <Alert color="red">{getApiErrorMessage(detail.error)}</Alert>;
  if (!detail.data) return <Text role="status">Loading review…</Text>;
  const { review, items, total } = detail.data;
  const pages = Math.ceil(total / 25);
  const canClose = review.total === (review.counts.resolved ?? 0) + (review.counts.retained ?? 0);
  return <SectionCard title={review.target + ' · ' + review.state}>
    <Stack>
      <Text>{review.scope} · {review.overdue ? 'Overdue' : 'Due'} {date(review.dueAt)}{review.openedAt && ' · Snapshot ' + date(review.openedAt)}</Text>
      {review.nextRun && <Text>{review.paused ? 'Paused' : 'Next run ' + date(review.nextRun)} · Every {review.intervalDays} days UTC</Text>}
      <Text>{review.total} assignments · {review.unassigned} need a reviewer</Text>
      <Group gap="sm">{Object.entries(statuses).map(([key, label]) => <Text key={key} size="sm">{label} {review.counts[key] ?? 0}</Text>)}</Group>
      {manage && <>
        {review.state === 'open' && <Text size="sm">Complete once every assignment is retained or its removal is verified.</Text>}
        <Group>
          {review.state === 'draft' && <Button disabled={transition.isPending} onClick={() => transition.mutate('launch')}>Launch review</Button>}
          {review.state === 'open' && <Button disabled={!canClose || transition.isPending} onClick={() => transition.mutate('complete')}>Complete review</Button>}
          {review.nextRun && review.state !== 'cancelled' && <Button variant="light" disabled={transition.isPending}
            onClick={() => transition.mutate(review.paused ? 'resume' : 'pause')}>{review.paused ? 'Resume schedule' : 'Pause schedule'}</Button>}
          {['draft', 'open'].includes(review.state) && <Button variant="light" color="red" disabled={transition.isPending}
            onClick={() => { if (window.confirm('Cancel this review and stop its schedule?')) transition.mutate('cancel'); }}>Cancel review</Button>}
          <Button variant="default" loading={download.isPending} onClick={() => download.mutate()}>Download evidence</Button>
        </Group>
        {(transition.isError || download.isError) && <Alert color="red">{getApiErrorMessage(transition.error ?? download.error)}</Alert>}
      </>}
      <NativeSelect label="Item status" value={status} onChange={event => { setStatus(event.currentTarget.value); setPage(1); }}>
        <option value="">All statuses</option>
        {Object.entries(statuses).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
      </NativeSelect>
      {items.length ? <Table.ScrollContainer minWidth={560}>
        <Table>
          <Table.Thead><Table.Tr><Table.Th>Principal</Table.Th><Table.Th>Source</Table.Th><Table.Th>Status</Table.Th>{manage && <Table.Th>Reviewer</Table.Th>}<Table.Th>Details</Table.Th></Table.Tr></Table.Thead>
          <Table.Tbody>{items.map(row => <Table.Tr key={row.id}>
            <Table.Td>{row.snapshot.principal}</Table.Td><Table.Td>{row.snapshot.source}</Table.Td><Table.Td>{row.status}</Table.Td>
            {manage && <Table.Td>{row.eligible || row.decision ? row.reviewerId : 'Needs reviewer'}</Table.Td>}
            <Table.Td><Button variant="subtle" aria-label={'Inspect ' + row.snapshot.principal + ' ' + row.snapshot.source} onClick={() => setItem(row)}>Inspect</Button></Table.Td>
          </Table.Tr>)}</Table.Tbody>
        </Table>
      </Table.ScrollContainer> : <Text>No matching assignments.</Text>}
      {(pages > 1 || page > 1) && <Pagination total={Math.max(pages, page)} value={page} onChange={setPage} />}
      {item && <Detail review={review} item={item} manage={manage} close={() => setItem(null)} />}
    </Stack>
  </SectionCard>;
}

export default function AccessReviewsPage() {
  const { permissions } = useAuth();
  const [params, setParams] = useSearchParams();
  const cache = useQueryClient();
  const rawId = params.get('applicationId');
  const applicationId = rawId && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(rawId) ? rawId : null;
  const coordinator = hasEveryPermission(permissions, coordinatorPermissions);
  const manage = coordinator && (params.get('view') === 'manage' || !!applicationId);
  const [selected, setSelected] = useState('');
  const list = useQuery({ queryKey: ['reviews', manage], queryFn: () => api.reviews.list(manage), gcTime: 0 });
  return <Stack>
    <PageHeader title="Access reviews" description="Review assignments and the permissions each one provides. Deadlines never change access." />
    {coordinator && <Group>
      <Button variant={manage ? 'default' : 'filled'} onClick={() => { setSelected(''); setParams({}); }}>My inbox</Button>
      <Button variant={manage ? 'filled' : 'default'} onClick={() => { setSelected(''); setParams({ view: 'manage' }); }}>Coordinate reviews</Button>
    </Group>}
    {manage && <Draft key={applicationId} applicationId={applicationId} created={id => { setSelected(id); void cache.invalidateQueries({ queryKey: ['reviews'] }); }} />}
    {list.isError && <Alert color="red">{getApiErrorMessage(list.error)}</Alert>}
    {list.data?.length === 0 && <Text>{manage ? 'No reviews yet.' : 'No assigned reviews.'}</Text>}
    {!!list.data?.length && <NativeSelect label={manage ? 'All reviews' : 'My reviews'} value={selected} onChange={event => setSelected(event.currentTarget.value)}>
      <option value="">Choose a review</option>
      {list.data.map(r => <option key={r.id} value={r.id}>{r.target} · {r.state} · {r.overdue ? 'Overdue' : 'Due'} {date(r.dueAt)} · {r.counts.undecided ?? 0} of {r.total} undecided</option>)}
    </NativeSelect>}
    {selected && <Campaign key={String(manage) + selected} id={selected} manage={manage} />}
  </Stack>;
}
