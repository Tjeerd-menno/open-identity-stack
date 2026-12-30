import { Alert, Anchor, Button, CloseButton, Group, Select, Skeleton, Stack, Text, TextInput, Title } from '@mantine/core';
import { Link } from 'react-router';
import { DataTable } from '@/components/DataTable';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ErrorState, PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { formatDateTime } from '@/lib/format';
import { hasEveryPermission, hasPermission, provisioningApprovalPermissions } from '@/lib/permissions';
import { usersRead } from '@/lib/generated-permissions';
import { useDebouncedSearch } from '@/lib/useDebouncedSearch';

function CorrelationIdInput({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const [draft, setDraft] = useDebouncedSearch(value, onChange);
  const input = useRef<HTMLInputElement>(null);
  return <TextInput ref={input} label="Correlation ID" value={draft} onChange={e => setDraft(e.currentTarget.value)}
    description="Optional. Copy X-Correlation-ID from the SCIM response headers, or correlationId from an error response."
    placeholder="e.g. 8c912ade…"
    rightSectionWidth={44} styles={{ input: { minHeight: 44 }, description: { lineHeight: 1.45 } }}
    rightSection={draft && <CloseButton size={44} aria-label="Clear history filter" onClick={() => {
      setDraft('');
      input.current?.focus();
    }} />} />;
}

export default function ProvisioningPage() {
  const auth = useAuth();
  const canApply = hasEveryPermission(auth.permissions, provisioningApprovalPermissions);
  const canReadUsers = hasPermission(auth.permissions, usersRead);
  const cache = useQueryClient();
  const [selected, setSelected] = useState<string | null>(null);
  const [groupId, setGroupId] = useState<string | null>(null);
  const [target, setTarget] = useState<string | null>(null);
  const inventory = useQuery({ queryKey: ['provisioning', 'inventory'], queryFn: api.provisioning.inventory });
  const { source, groups, group, label, targetOptions } = useMappingOptions(inventory.data, selected, groupId);
  const { preview, apply, reset, busy, error, impact, changes } = useMappingChange(group?.id, target);
  const refresh = <Button variant="default" disabled={busy} loading={inventory.isFetching} onClick={() => {
    reset();
    void cache.invalidateQueries({ queryKey: ['provisioning'] });
  }}>Refresh</Button>;
  const header = <PageHeader title="Provisioning" description="See how directory groups affect local access."
    actions={inventory.isSuccess && refresh} />;
  if (inventory.isPending) return <>{header}<Skeleton height={36} role="status" aria-label="Loading directory sources" /></>;
  if (inventory.isError) return <>{header}
    <Alert color="red" title="Could not load directory sources">
      {getApiErrorMessage(inventory.error)}
      <Group mt="sm">{refresh}</Group>
    </Alert>
  </>;
  if (!inventory.data.sources.length) return <>{header}<Text>No directory sources recorded.</Text></>;
  return <Stack gap="lg">
    {header}
    {error && <Alert color="red" title="Provisioning request failed">{getApiErrorMessage(error)}</Alert>}
    <Select label="Source" searchable value={source || null} data={inventory.data.sources}
      disabled={busy} allowDeselect={false} onChange={value => {
        reset(); setSelected(value); setGroupId(null); setTarget(null);
      }} />
    <SectionCard title="Group mapping" description="Select an external group to preview how membership changes affect local access. Clear the local group to remove the mapping.">
      <Stack gap="sm">
        <ExternalGroupSelect key={source} groups={groups} busy={busy} groupId={groupId} onChange={value => {
          reset(); setGroupId(value); setTarget(groups.find(g => g.id === value)?.localGroupId ?? null);
        }} />
        {group && <>
          <Text size="sm" style={{ overflowWrap: 'anywhere' }}>Current local group · {label(group.localGroupId)} · Revision {group.revision}</Text>
          <Select label="Local group" placeholder="No mapping" clearable searchable disabled={busy} value={target}
            data={targetOptions} onChange={value => { reset(); setTarget(value); }} />
          <Group>
            <Button variant={impact ? 'default' : 'filled'} mih={44} loading={preview.isPending} disabled={busy}
              onClick={() => { apply.reset(); preview.mutate(); }}>Preview impact</Button>
          </Group>
          {apply.isSuccess && <Alert color="green">Mapping applied.</Alert>}
          {preview.data?.conflict && <Alert color="orange">{preview.data.conflict}</Alert>}
        </>}
      </Stack>
    </SectionCard>
    {impact && <Stack gap="sm" style={{ overflowWrap: 'anywhere' }}>
      <Title order={2} size="md" ref={changes} tabIndex={-1}>Access changes</Title>
      <Text size="sm">{group?.displayName} → {target ? label(target) : 'Remove local mapping'}</Text>
      <ImpactDetails impact={impact} label={label} canReadUsers={canReadUsers} />
      {canApply && <Group justify="flex-end">
        <Button mih={44} loading={apply.isPending} disabled={busy} onClick={() => apply.mutate()}>Approve and apply</Button>
      </Group>}
    </Stack>}
    <SyncHistory key={source} source={source} />
  </Stack>;
}

function SyncHistory({ source }: { source: string }) {
  const [correlation, setCorrelation] = useState('');
  const handleCorrelationChange = useCallback((next: string) => setCorrelation(next.trim()), []);
  const history = useQuery({
    queryKey: ['provisioning', 'history', source, correlation],
    enabled: !!source,
    queryFn: () => api.provisioning.history(source, correlation),
  });
  return <SectionCard title="Synchronization history" description={!history.isSuccess ? undefined : history.data.lastSuccess
    ? 'Last success ' + formatDateTime(history.data.lastSuccess) : 'No successful synchronization recorded.'}>
    <Stack>
      <CorrelationIdInput value={correlation} onChange={handleCorrelationChange} />
      {history.isLoading && <Skeleton height={36} role="status" aria-label="Loading synchronization history" />}
      {history.isError && <ErrorState title="History unavailable" message={getApiErrorMessage(history.error)}
        onRetry={() => void history.refetch()} />}
      {history.isSuccess && !history.data.events.length && <Text c="dimmed" role="status">
        {correlation ? 'No events match this correlation ID.' : 'No events are available for this source.'}
      </Text>}
      {history.isSuccess && history.data.events.map(event => <Stack key={event.id} gap={2} style={{ overflowWrap: 'anywhere' }}>
        <Text fw={600} size="sm">{formatDateTime(event.timestamp)} · {event.operation} · {event.status}</Text>
        <Text size="sm">{event.reason}</Text><Text size="xs" c="dimmed">{event.correlationId}</Text>
      </Stack>)}
    </Stack>
  </SectionCard>;
}

function ImpactDetails({ impact, label, canReadUsers }: {
  impact: Awaited<ReturnType<typeof api.provisioning.preview>>;
  label: (id: string | null) => string;
  canReadUsers: boolean;
}) {
  let joining = 0;
  let leaving = 0;
  let losingPermissions = 0;
  for (const change of impact.changes) {
    if (change.addGroup) joining++;
    if (change.removeGroup) leaving++;
    if (change.removed.length) losingPermissions++;
  }
  return <>
    <Group gap="md" role="status">
      <Text fw={600} size="sm">Joining groups · {joining}</Text>
      <Text fw={600} size="sm">Leaving groups · {leaving}</Text>
      <Text fw={600} size="sm">Users losing permissions · {losingPermissions}</Text>
    </Group>
    <Text size="sm">Local group permissions · {impact.permissions.join(', ') || 'None'}</Text>
    <DataTable rows={impact.changes} getRowKey={change => change.userId} emptyTitle="No current members." emptyIcon="users"
      columns={[
        { key: 'userId', header: 'User ID', width: '21%', render: change => canReadUsers
          ? <Anchor component={Link} to={`/users/${encodeURIComponent(change.userId)}`} target="_blank" rel="noopener"
              aria-label={`View user ${change.userId} in a new tab`} size="sm">{change.userId}</Anchor>
          : change.userId },
        { key: 'join', header: 'Join', width: '14%', render: change => label(change.addGroup) },
        { key: 'leave', header: 'Leave', width: '14%', render: change => label(change.removeGroup) },
        { key: 'added', header: 'Added', width: '17%', render: change => change.added.join(', ') || '—' },
        { key: 'removed', header: 'Removed', width: '17%', render: change => change.removed.join(', ') || '—' },
        { key: 'retained', header: 'Retained', width: '17%', render: change => change.retained.join(', ') || '—' },
      ]} />
  </>;
}

function ExternalGroupSelect({ groups, groupId, busy, onChange }: {
  groups: Awaited<ReturnType<typeof api.provisioning.inventory>>['groups'];
  groupId: string | null;
  busy: boolean;
  onChange: (value: string | null) => void;
}) {
  const [groupSearch, setGroupSearch] = useState('');
  const externalGroup = useRef<HTMLInputElement>(null);
  const groupOptions = useMemo(
    () => groups.map(g => ({ value: g.id, label: `${g.displayName} · ${g.externalId}` })),
    [groups]
  );
  const searching = groupSearch && groupSearch !== groupOptions.find(option => option.value === groupId)?.label;
  return <Select ref={externalGroup} label="External group" searchable searchValue={groupSearch} onSearchChange={setGroupSearch}
    rightSectionPointerEvents={searching ? 'auto' : 'none'} rightSectionWidth={44}
    rightSection={searching
      ? <CloseButton aria-label="Clear external group search" w={44} h={{ base: 44, sm: 34 }} onMouseDown={event => event.preventDefault()}
          onClick={() => {
            setGroupSearch('');
            externalGroup.current?.click();
          }} /> : undefined}
    disabled={busy || !groupOptions.length} value={groupId}
    placeholder={groupOptions.length ? 'Search external groups' : 'No groups recorded for this source'}
    data={groupOptions}
    nothingFoundMessage="No matching groups. Clear your search to see all groups." onChange={onChange} />;
}

function useMappingOptions(
  inventory: Awaited<ReturnType<typeof api.provisioning.inventory>> | undefined,
  selected: string | null,
  groupId: string | null,
) {
  const source = selected ?? inventory?.sources[0] ?? '';
  const groups = useMemo(
    () => inventory?.groups.filter(g => g.source === source) ?? [],
    [inventory?.groups, source]
  );
  const group = useMemo(() => groups.find(g => g.id === groupId), [groups, groupId]);
  const targets = inventory?.targets;
  const targetLabels = useMemo(
    () => new Map((targets ?? []).map(item => [item.id, item.name])),
    [targets]
  );
  const targetOptions = useMemo(
    () => (targets ?? []).map(g => ({ value: g.id, label: g.name })),
    [targets]
  );
  const label = (id: string | null) => (id === null ? 'None' : (targetLabels.get(id) ?? id));

  return { source, groups, group, label, targetOptions };
}

function useMappingChange(groupId: string | undefined, target: string | null) {
  const changes = useRef<HTMLHeadingElement>(null);
  const cache = useQueryClient();
  const preview = useMutation({ mutationFn: () => api.provisioning.preview(groupId!, target) });
  useEffect(() => {
    if (!preview.isSuccess || preview.data.conflict) return;
    changes.current?.focus({ preventScroll: true });
    changes.current?.scrollIntoView({ block: 'start' });
  }, [preview.isSuccess, preview.data]);
  const apply = useMutation({
    mutationFn: () => api.provisioning.apply(groupId!, target, preview.data!.revision),
    onSettled: async () => {
      preview.reset();
      await cache.invalidateQueries({ queryKey: ['provisioning'] });
    },
  });
  const reset = () => { preview.reset(); apply.reset(); };
  const error = preview.error ?? apply.error;
  const busy = preview.isPending || apply.isPending;
  const impact = groupId && !preview.data?.conflict ? preview.data : undefined;
  return { preview, apply, reset, busy, error, impact, changes };
}
