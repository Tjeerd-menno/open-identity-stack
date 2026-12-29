import { RowPlaceholders } from '@/components/Loading';
import { Alert, Button, Checkbox, Group, Paper, Select, SimpleGrid, Stack, Table, Text, TextInput } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { useQuery } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import type { AccessPreview, AssignmentChange } from '@openidentitystack/admin-api-client';
import { api, getApiErrorMessage } from '@/lib/api';

type Selection = { applicationId: string; resourceId: string; userId: string };
const actions: Record<AssignmentChange, string> = {
  'add-role': 'Add direct role',
  'remove-role': 'Remove direct role',
  'add-group': 'Add group membership',
  'remove-group': 'Remove group membership',
};

export function WhatIfPanel(selection: Selection) {
  const [change, setChange] = useState<AssignmentChange | null>(null);
  if (!change) return <Button variant="light" onClick={() => setChange('add-role')}>What-if analysis</Button>;
  return <Paper withBorder p="md">
    <Stack>
      <Group justify="space-between">
        <Text fw={600}>What-if analysis</Text>
        <Button size="xs" variant="subtle" onClick={() => setChange(null)}>Close preview</Button>
      </Group>
      <Text size="sm">Preview one change for this resource. No assignments will be saved.</Text>
      <Select label="Proposed change" allowDeselect={false} value={change}
        data={Object.entries(actions).map(([value, label]) => ({ value, label }))}
        onChange={(value) => setChange(value as AssignmentChange)} />
      <TargetPicker key={change} {...selection} change={change} />
    </Stack>
  </Paper>;
}

function TargetPicker({ change, ...selection }: Selection & { change: AssignmentChange }) {
  const role = change.endsWith('role');
  const [search, setSearch] = useState('');
  const [term] = useDebouncedValue(search.trim(), 250);
  const [target, setTarget] = useState<string | null>(null);
  const options = useQuery({
    queryKey: ['preview-options', role, term],
    queryFn: async () => {
      const params = { page: 1, pageSize: 25, search: term || undefined };
      const result = role ? await api.roles.getRoles(params) : await api.groups.getGroups(params);
      return {
        total: result.totalCount,
        data: result.items.map((item) => ({
          value: item.id, label: item.name, disabled: 'isActive' in item && !item.isActive,
        })),
      };
    },
  });
  return <>
    <SimpleGrid cols={{ base: 1, sm: 2 }}>
      <TextInput label={role ? 'Find a role' : 'Find a group'} value={search} placeholder="Search by name"
        onChange={(event) => { setSearch(event.currentTarget.value); setTarget(null); }} />
      <Select label={role ? 'Role' : 'Group'} value={target} onChange={setTarget}
        data={options.data?.data ?? []} nothingFoundMessage="No matches"
        description={(options.data?.total ?? 0) > 25 ? 'Showing 25 results. Narrow the search to see others.' : undefined}
        disabled={options.isPending || term !== search.trim()} />
    </SimpleGrid>
    {options.error && <Alert color="red">{getApiErrorMessage(options.error)}</Alert>}
    {target && !options.error && <Preview key={target} {...selection} change={change} target={target} />}
  </>;
}

function Preview({ applicationId, resourceId, userId, change, target }: Selection & { change: AssignmentChange; target: string }) {
  const query = useQuery({
    queryKey: ['access-preview', applicationId, resourceId, userId, change, target],
    queryFn: () => api.applications.previewDelegatedAccess(applicationId, resourceId, userId, change, target),
    gcTime: 0,
    retry: false,
  });
  if (query.error) return <Alert color="red">{getApiErrorMessage(query.error)}</Alert>;
  if (!query.data) return <RowPlaceholders rows={4} columns={4} height={36} />;
  if (query.data.notice) return <Alert>{query.data.notice}</Alert>;
  return <Comparison permissions={query.data.permissions} />;
}

function Comparison({ permissions }: Pick<AccessPreview, 'permissions'>) {
  const [showAll, setShowAll] = useState(false);
  const { changed, gained, tokenChanges } = useMemo(() => {
    const diff: AccessPreview['permissions'] = [];
    let gainedCount = 0;
    let tokenChangeCount = 0;
    for (let i = 0; i < permissions.length; i++) {
      const item = permissions[i];
      if (item.grantedBefore !== item.grantedAfter) {
        diff.push(item);
        if (item.grantedAfter) gainedCount++;
        if (item.allowedByClient) tokenChangeCount++;
      }
    }
    return { changed: diff, gained: gainedCount, tokenChanges: tokenChangeCount };
  }, [permissions]);
  const visible = showAll ? permissions : changed;
  return <>
    <Group>
      {changed.length ? <>
        <Text fw={600} size="sm">{gained} gained</Text>
        <Text fw={600} size="sm">{changed.length - gained} lost</Text>
        <Text size="sm">Delegated token changes: {tokenChanges}</Text>
      </> : <Text>No permission changes for this resource.</Text>}
      <Checkbox label="Show unchanged" checked={showAll} onChange={(event) => setShowAll(event.currentTarget.checked)} />
    </Group>
    {visible.length > 0 && <Table.ScrollContainer minWidth={500}>
      <Table>
        <Table.Thead><Table.Tr><Table.Th>Permission</Table.Th><Table.Th>Current</Table.Th><Table.Th>Proposed</Table.Th><Table.Th>Delegated token</Table.Th></Table.Tr></Table.Thead>
        <Table.Tbody>{visible.map((item) => <Table.Tr key={item.permission}>
          <Table.Td><Text size="sm" ff="monospace">{item.permission}</Text></Table.Td>
          <Table.Td>{item.grantedBefore ? 'Granted' : 'Absent'}</Table.Td>
          <Table.Td>{item.grantedAfter ? 'Granted' : 'Absent'}</Table.Td>
          <Table.Td>{tokenImpact(item)}</Table.Td>
        </Table.Tr>)}</Table.Tbody>
      </Table>
    </Table.ScrollContainer>}
  </>;
}

function tokenImpact(item: AccessPreview['permissions'][number]) {
  if (!item.allowedByClient) return 'Blocked by ceiling';
  if (item.grantedBefore !== item.grantedAfter) return item.grantedAfter ? 'Added' : 'Removed';
  return item.grantedAfter ? 'Still included' : 'Still excluded';
}
