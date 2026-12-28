import { Alert, Button, Group, Select, Stack, Table, Text, TextInput } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { formatDateTime } from '@/lib/format';
import { hasEveryPermission, provisioningApprovalPermissions } from '@/lib/permissions';

export default function ProvisioningPage() {
  const auth = useAuth();
  const canApply = hasEveryPermission(auth.permissions, provisioningApprovalPermissions);
  const cache = useQueryClient();
  const [selected, setSelected] = useState<string | null>(null);
  const [groupId, setGroupId] = useState<string | null>(null);
  const [target, setTarget] = useState<string | null>(null);
  const [filter, setFilter] = useState('');
  const [correlation] = useDebouncedValue(filter.trim(), 300);
  const inventory = useQuery({ queryKey: ['provisioning', 'inventory'], queryFn: api.provisioning.inventory });
  const source = selected ?? inventory.data?.sources[0] ?? '';
  const groups = inventory.data?.groups.filter(g => g.source === source) ?? [];
  const group = groups.find(g => g.id === groupId);
  const targets = inventory.data?.targets ?? [];
  const label = (id: string | null) => targets.find(item => item.id === id)?.name ?? id ?? 'None';
  const history = useQuery({
    queryKey: ['provisioning', 'history', source, correlation],
    enabled: !!source,
    queryFn: () => api.provisioning.history(source, correlation),
  });
  const preview = useMutation({ mutationFn: () => api.provisioning.preview(group!.id, target) });
  const apply = useMutation({
    mutationFn: () => api.provisioning.apply(group!.id, target, preview.data!.revision),
    onSettled: async () => {
      preview.reset();
      await cache.invalidateQueries({ queryKey: ['provisioning'] });
    },
  });
  const reset = () => { preview.reset(); apply.reset(); };
  const error = inventory.error ?? history.error ?? preview.error ?? apply.error;
  const busy = preview.isPending || apply.isPending;
  return <Stack gap="lg">
    <PageHeader title="Provisioning" description="Review directory memberships and their effect on local access."
      actions={<Button variant="default" disabled={busy} onClick={() => {
        reset();
        void cache.invalidateQueries({ queryKey: ['provisioning'] });
      }}>Refresh</Button>} />
    {error && <Alert color="red" title="Provisioning request failed">{getApiErrorMessage(error)}</Alert>}
    <Select label="Source" searchable value={source || null} data={inventory.data?.sources ?? []}
      disabled={busy} allowDeselect={false} onChange={value => {
        reset(); setSelected(value); setGroupId(null); setTarget(null); setFilter('');
      }} />
    <SectionCard title="Group mapping" description="Preview the current target to reconcile stored memberships. Clear the target to withdraw this mapping.">
      <Stack gap="sm">
        <Select label="External group" searchable disabled={busy} value={groupId}
          data={groups.map(g => ({ value: g.id, label: `${g.displayName} · ${g.externalId}` }))}
          nothingFoundMessage="No groups recorded" onChange={value => {
            reset(); setGroupId(value); setTarget(groups.find(g => g.id === value)?.localGroupId ?? null);
          }} />
        {group && <>
          <Text size="sm">Current target {label(group.localGroupId)} · Revision {group.revision}</Text>
          <Select label="Local group" placeholder="No mapping" clearable searchable disabled={busy} value={target}
            data={targets.map(g => ({ value: g.id, label: g.name }))} onChange={value => { reset(); setTarget(value); }} />
          <Group>
            <Button loading={preview.isPending} disabled={busy} onClick={() => { apply.reset(); preview.mutate(); }}>Preview impact</Button>
            {canApply && preview.data && !preview.data.conflict &&
              <Button loading={apply.isPending} disabled={busy} onClick={() => apply.mutate()}>Approve and apply</Button>}
          </Group>
          {apply.isSuccess && <Alert color="green">Mapping applied.</Alert>}
          {preview.data?.conflict && <Alert color="orange">{preview.data.conflict}</Alert>}
          {preview.data && !preview.data.conflict && <>
            <Text size="sm">Target permissions {preview.data.permissions.join(', ') || 'None'}</Text>
            <Table.ScrollContainer minWidth={720}>
              <Table>
                <Table.Thead><Table.Tr>{['User ID', 'Join', 'Leave', 'Added', 'Removed', 'Retained'].map(title =>
                  <Table.Th key={title}>{title}</Table.Th>)}</Table.Tr></Table.Thead>
                <Table.Tbody>{preview.data.changes.map(c => <Table.Tr key={c.userId}>
                  <Table.Td>{c.userId}</Table.Td><Table.Td>{label(c.addGroup)}</Table.Td><Table.Td>{label(c.removeGroup)}</Table.Td>
                  <Table.Td>{c.added.join(', ') || '—'}</Table.Td><Table.Td>{c.removed.join(', ') || '—'}</Table.Td>
                  <Table.Td>{c.retained.join(', ') || '—'}</Table.Td>
                </Table.Tr>)}</Table.Tbody>
              </Table>
            </Table.ScrollContainer>
            {!preview.data.changes.length && <Text c="dimmed">No current members.</Text>}
          </>}
        </>}
      </Stack>
    </SectionCard>
    <SectionCard title="Synchronization history" description={history.data?.lastSuccess
      ? 'Last success ' + formatDateTime(history.data.lastSuccess) : 'No successful synchronization recorded.'}>
      <Stack>
        <TextInput label="Correlation ID" value={filter} onChange={e => setFilter(e.currentTarget.value)} />
        {!history.isLoading && !history.data?.events.length && <Text c="dimmed">No matching events.</Text>}
        {history.data?.events.map(event => <Stack key={event.id} gap={2}>
          <Text fw={600} size="sm">{formatDateTime(event.timestamp)} · {event.operation} · {event.status}</Text>
          <Text size="sm">{event.reason}</Text><Text size="xs" c="dimmed">{event.correlationId}</Text>
        </Stack>)}
      </Stack>
    </SectionCard>
  </Stack>;
}
