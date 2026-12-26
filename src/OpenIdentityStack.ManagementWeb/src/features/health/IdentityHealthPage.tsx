import { Alert, Badge, Button, Group, Skeleton, Stack, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { formatDateTime } from '@/lib/format';
import { applicationsRead, applicationPermissionsRead, providersRead, usersRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';

const links: Record<string, { permission: string; path: string; label: string }> = {
  provider: { permission: providersRead, path: '/providers', label: 'Review providers' },
  credentials: { permission: applicationsRead, path: '/applications', label: 'Review applications' },
  permissions: { permission: applicationPermissionsRead, path: '/application-permissions', label: 'Review permissions' },
};
const levels = {
  critical: { order: 0, label: 'Critical', color: 'red' },
  warning: { order: 1, label: 'Review', color: 'orange' },
  healthy: { order: 2, label: 'Healthy', color: 'teal' },
};

export default function IdentityHealthPage() {
  const { permissions } = useAuth();
  const { data, error, isFetching, refetch } = useQuery({
    queryKey: ['identity-health'],
    queryFn: api.settings.getIdentityHealth,
    refetchInterval: 60_000,
  });
  const checks = [...(data?.checks ?? [])].sort((a, b) => levels[a.status].order - levels[b.status].order);
  return <Stack gap="lg">
    <PageHeader title="Identity Health Center"
      actions={<Button variant="default" loading={isFetching} onClick={() => void refetch()}>Refresh</Button>} />
    {error && <Alert color="red" title={data ? 'Refresh failed. Showing the last report.' : 'Health report unavailable'}>
      {getApiErrorMessage(error)}
    </Alert>}
    {!data && isFetching && <SectionCard title="Identity checks" description="Last checked —">
      <Stack aria-label="Loading checks" aria-busy>
        {['readiness', 'issuer', 'signing', 'encryption', ...Object.keys(links)].map(key => <Group key={key} align="start">
          <Skeleton width={90} height={20} />
          <Stack gap={6} style={{ flex: '1 1 260px' }}><Skeleton height={16} width="35%" /><Skeleton height={18} /></Stack>
          {links[key] && hasPermission(permissions, links[key].permission) && <Skeleton width={120} height={26} />}
        </Group>)}
      </Stack>
    </SectionCard>}
    {data && <>
      <SectionCard title="Identity checks" description={`Last checked ${formatDateTime(data.checkedAt)}`}>
        <Stack gap="md">
          {checks.map(item => {
            const link = links[item.id];
            const level = levels[item.status];
            return <Group key={item.id} wrap="wrap" align="start" gap="md">
              {item.status === 'healthy' ? <Text size="sm" w={90}>{level.label}</Text> :
                <Badge w={90} variant="light" color={level.color}>{level.label}</Badge>}
              <div style={{ flex: '1 1 260px' }}>
                <Text fw={600} size="sm">{item.title}</Text>
                <Text size="sm" c="dimmed">{item.detail}</Text>
              </div>
              {link && hasPermission(permissions, link.permission) &&
                <Button component={Link} to={link.path} size="compact-sm" variant="subtle">{link.label}</Button>}
            </Group>;
          })}
        </Stack>
      </SectionCard>
      <Group gap="sm">
        <Text size="sm">Temporary role assignments: {data.temporaryRoles}</Text>
        {data.temporaryRoles > 0 && hasPermission(permissions, usersRead) && <Link to="/users">Review user roles</Link>}
      </Group>
    </>}
  </Stack>;
}
