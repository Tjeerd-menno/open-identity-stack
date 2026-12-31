import { Button, Stack, Text } from '@mantine/core';
import { all } from '@/lib/generated-permissions';
import { usePermissionCatalog } from './use-permission-catalog';

export function PermissionLabel({ permission, label, loading }: { permission: string; label?: string; loading: boolean }) {
  return <Text size="sm" style={{ overflowWrap: 'anywhere' }}>
    <Text span inherit>{permission.trim() === all ? 'All current and future platform permissions'
      : label || (loading ? 'Loading name…' : 'Name unavailable')}</Text>{' '}
    <Text span size="sm" className="mw-mono" c="dimmed">{permission}</Text>
  </Text>;
}

export function PermissionList({ permissions }: { permissions: string[] }) {
  const catalog = usePermissionCatalog(permissions.length > 0);
  if (!permissions.length) return <Text size="sm" role="status">No platform permissions.</Text>;
  return <>
    <Stack gap={4} component="ul" my={0} pl="md">
      {permissions.map(key => <li key={key}>
        <PermissionLabel permission={key} loading={catalog.isLoading}
          label={catalog.data?.items.find(i => i.permission === key)?.displayName} />
      </li>)}
    </Stack>
    {catalog.isError && <Button variant="default" mih={44} loading={catalog.isFetching}
      onClick={() => void catalog.refetch()}>Retry permission names</Button>}
  </>;
}
