import { Alert, Button, Group, NativeSelect, Pagination, Select, Stack, Table, Text, TextInput } from '@mantine/core';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { useAuth } from '@/lib/auth-context';
import { coordinatorPermissions, hasEveryPermission } from '@/lib/permissions';
import { isApiError, type EffectiveAccessFilter, type EffectiveAccessPath, type EffectivePrincipal } from '@openidentitystack/admin-api-client';
import { Modal } from '@/components/Modal';
import { SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { usersRead } from '@/lib/generated-permissions';
import { downloadEffectiveAccess, effectiveAccessCsv } from './effective-access-csv';

const sources = { direct: 'Direct role', manual: 'Manual membership', scim: 'SCIM', oidc: 'OIDC', application: 'Application grant' };

type Props = { applicationId: string; clientId: string; initialResource: string | null };

export default function EffectiveAccess({ applicationId, clientId, initialResource }: Props) {
  const { permissions } = useAuth();
  const resources = useQuery({ queryKey: ['protected-resources'], queryFn: () => api.applications.listProtectedResources() });
  const [resource, setResource] = useState(initialResource);
  const [filter, setFilter] = useState<EffectiveAccessFilter>({ applicationId: initialResource ? undefined : applicationId, permission: '' });
  const [permission, setPermission] = useState('');
  const chosen = resources.data?.find(r => r.id === resource);
  const field = (name: keyof EffectiveAccessFilter) => ({
    value: filter[name] ?? '',
    onChange: (event: React.ChangeEvent<HTMLSelectElement>) => setFilter({ ...filter, [name]: event.currentTarget.value || undefined }),
  });

  return <SectionCard title="Effective access">
    <Stack>
      <Text size="sm">Check who could receive a permission in a new token. Sign-in, consent, existing tokens and the API’s own rules are evaluated separately.</Text>
      {hasEveryPermission(permissions, coordinatorPermissions) && <Group>
        <Button component={Link} to={`/access-reviews?applicationId=${applicationId}`} variant="light">Start review for {clientId}</Button>
      </Group>}
      {resources.isError && <Alert color="red">{getApiErrorMessage(resources.error)}</Alert>}
      <Group grow align="end">
        <Select label="Protected resource" searchable placeholder="Choose a resource" value={resource}
          onChange={id => { setResource(id); setPermission(''); setFilter({ ...filter, permission: '' }); }}
          data={resources.data?.map(r => ({ value: r.id, label: r.displayName + ' — ' + r.scope })) ?? []} />
        <NativeSelect label="Application scope" {...field('applicationId')}>
          <option value={applicationId}>{clientId}</option><option value="">All applications</option>
        </NativeSelect>
      </Group>
      <Group grow>
        <NativeSelect label="Principal type" {...field('principalType')}>
          <option value="">All principals</option><option value="user">Users</option><option value="machine">Machine applications</option>
        </NativeSelect>
        <NativeSelect label="Assignment source" {...field('source')}>
          <option value="">All sources</option>
          {Object.entries(sources).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
        </NativeSelect>
        <NativeSelect label="Assignment expiry" {...field('expiry')}>
          <option value="">Any expiry</option><option value="temporary">Temporary</option><option value="permanent">No expiry</option>
        </NativeSelect>
      </Group>
      <form onSubmit={event => { event.preventDefault(); setFilter({ ...filter, permission: permission.trim() }); }}>
        <Group align="end">
          <TextInput flex={1} required maxLength={255} label="Permission key" placeholder={chosen?.isAdministrative ? usersRead : 'orders:invoice:read'}
            description={chosen && 'Namespaces: ' + chosen.permissionNamespaces.join(', ')}
            value={permission} onChange={event => setPermission(event.currentTarget.value)} />
          <Button type="submit" disabled={!chosen || !permission.trim()}>Find access</Button>
        </Group>
      </form>
      {chosen && filter.permission && permission.trim() === filter.permission && !resources.isError &&
        <Inventory key={JSON.stringify([chosen.id, filter])} resourceId={chosen.id} filter={filter} />}
    </Stack>
  </SectionCard>;
}

function Inventory({ resourceId, filter }: { resourceId: string; filter: EffectiveAccessFilter }) {
  const [{ page, revision }, navigate] = useState<{ page: number; revision?: string }>({ page: 1 });
  const [detail, setDetail] = useState<EffectivePrincipal | null>(null);
  const [preview, setPreview] = useState<EffectiveAccessPath | null>(null);
  const query = useQuery({
    queryKey: ['effective-access', resourceId, filter, page, revision],
    queryFn: () => api.applications.listEffectiveAccess(resourceId, filter, page, revision),
    gcTime: 0, retry: false, refetchOnWindowFocus: false,
  });
  const report = query.data;
  const action = useMutation({
    mutationFn: async (path: EffectiveAccessPath | null) => {
      if (!report) return;
      if (path) {
        await api.applications.listEffectiveAccess(resourceId, filter, page, report.revision);
      } else {
        const exported = await api.applications.exportEffectiveAccess(resourceId, filter, report.revision);
        if (exported.revision !== report.revision || exported.resourceId !== resourceId ||
            exported.permission !== filter.permission || exported.totalCount !== report.totalCount) {
          throw new Error('Report changed. Refresh the inventory.');
        }
        return effectiveAccessCsv(exported);
      }
    },
  });
  const error = query.error ?? action.error;
  const refresh = () => {
    action.reset();
    setDetail(null);
    setPreview(null);
    if (revision) navigate({ page: 1 });
    else void query.refetch();
  };
  if (error) return <Alert color="red" role="alert">
    {isApiError(error) && error.status === 403 ? 'You no longer have permission to view this inventory.' : getApiErrorMessage(error)}
    <Button variant="subtle" onClick={refresh}>Refresh inventory</Button>
  </Alert>;
  if (!report || query.isFetching) return <Text role="status">Checking access…</Text>;
  return <>
    <Group justify="space-between">
      <Text size="sm" role="status">{report.totalCount} results · Evaluated {new Date(report.evaluatedAt).toLocaleString()}</Text>
      <Group>
        <Button variant="subtle" onClick={refresh} disabled={action.isPending}>Refresh inventory</Button>
        {!!report.totalCount && <Button variant="light" loading={action.isPending && !detail}
          onClick={() => action.mutate(null, { onSuccess: data => { if (data) downloadEffectiveAccess(data); } })}>Export CSV</Button>}
      </Group>
    </Group>
    {report.blocker ? <Alert>{report.blocker}</Alert> : !report.totalCount ? <Text>No matching principals.</Text> : <>
      <Table.ScrollContainer minWidth={560}>
        <Table>
          <Table.Thead><Table.Tr><Table.Th>Principal</Table.Th><Table.Th>Application</Table.Th><Table.Th>Access paths</Table.Th></Table.Tr></Table.Thead>
          <Table.Tbody>{report.items.map(item => <Table.Tr key={[item.applicationId, item.principalType, item.principalId].join('/')}>
            <Table.Td>{item.displayName}<Text size="xs" c="dimmed">{item.principalType === 'user' ? 'User' : 'Machine'} · {item.principalId}</Text></Table.Td>
            <Table.Td>{item.clientId}</Table.Td>
            <Table.Td><Button variant="subtle" disabled={action.isPending} aria-label={'View paths for ' + item.displayName + ' via ' + item.clientId}
              onClick={() => setDetail(item)}>View paths ({item.paths.length})</Button></Table.Td>
          </Table.Tr>)}</Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {report.totalCount > 25 && <Pagination value={page} total={Math.ceil(report.totalCount / 25)}
        onChange={next => navigate({ page: next, revision: report.revision })} disabled={action.isPending} />}
    </>}
    {detail && <Modal opened title={'Access paths for ' + detail.displayName} onClose={() => { setDetail(null); setPreview(null); }}>
      <Stack>
        <Text>{report.permission} via {detail.clientId}</Text>
        <Text size="sm">All matching paths are shown, including alternatives outside the source and expiry filters. Previews change no assignments.</Text>
        {detail.paths.map(path => <Stack gap={4} key={JSON.stringify(path)}>
          <Text fw={600}>{describe(path)}</Text>
          <Text size="sm">{path.directory ? 'Managed by ' + path.directory + ' · ' + path.directoryGroupId : 'Managed locally'}
            {' · '}{path.expiresAt ? 'Expires ' + new Date(path.expiresAt).toLocaleString() : 'No expiry'}</Text>
          <Button variant="light" disabled={action.isPending} onClick={() => {
            setPreview(null);
            action.mutate(path, { onSuccess: () => setPreview(path) });
          }}>Preview removal of {sources[path.source]}</Button>
          {preview === path && <RemainingPaths paths={detail.paths} removed={path} />}
        </Stack>)}
      </Stack>
    </Modal>}
  </>;
}

function describe(path: EffectiveAccessPath) {
  return [sources[path.source], path.directory, path.group, path.role].filter(Boolean).join(' → ');
}

function RemainingPaths({ paths, removed }: { paths: EffectiveAccessPath[]; removed: EffectiveAccessPath }) {
  // A membership can contribute through several mappings of the same group.
  const remaining = paths.filter(path => path.source !== removed.source || (removed.groupId
    ? path.groupId !== removed.groupId || path.directoryGroupId !== removed.directoryGroupId
    : path.roleId !== removed.roleId));
  return <Alert role="status" color={remaining.length ? 'blue' : 'orange'}>
    {remaining.length ? 'Access retained through ' + remaining.map(describe).join(', ') : 'Removing this assignment would remove this permission.'}
  </Alert>;
}
