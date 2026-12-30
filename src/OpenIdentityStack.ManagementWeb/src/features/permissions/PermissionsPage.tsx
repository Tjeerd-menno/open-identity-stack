import { Box, Button, Text } from '@mantine/core';
import { useDisclosure } from '@mantine/hooks';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useDirectory } from '@/lib/useDirectory';
import type { RegisteredApplicationListItem } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { IdentityPlaceholder, type Column } from '@/components/DataTable';
import { FilterToolbar } from '@/components/FilterToolbar';
import { PagedTable } from '@/components/ListControls';
import { PageHeader, StatusBadge } from '@/components/primitives';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { applicationPermissionsWrite, groupsRead, usersRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { RegisterManifestModal } from './RegisterManifestModal';

export function PermissionsPage() {
  const auth = useAuth();
  const canWrite = hasPermission(auth.permissions, applicationPermissionsWrite);
  const canReadUsers = hasPermission(auth.permissions, usersRead);
  const canReadGroups = hasPermission(auth.permissions, groupsRead);
  const [registerOpened, registerControls] = useDisclosure(false);
  const { search, setSearch, page, setPage, pageSize, changePageSize, focusRowKey, rowLink } = useDirectory();

  const query = useQuery({
    queryKey: ['application-permissions', { page, pageSize, search, canReadUsers, canReadGroups }],
    queryFn: () => api.applicationPermissions.getRegisteredApplications({ page, pageSize, search: search || undefined }),
    placeholderData: keepPreviousData,
  });

  const columns: Column<RegisteredApplicationListItem>[] = [
    {
      key: 'app',
      header: 'Application',
      placeholder: <IdentityPlaceholder />,
      render: (item) => (
        <Box style={{ minWidth: 0 }}>
          <Text fw={600} size="sm">
            {item.displayName}
          </Text>
          <Text c="dimmed" className="mw-mono" size="xs">
            {item.applicationIdentifier}
          </Text>
        </Box>
      ),
    },
    {
      key: 'owner',
      header: 'Owner',
      render: (item) => {
        const canRead = item.ownerType === 'User' ? canReadUsers : item.ownerType === 'Group' && canReadGroups;
        const name = canRead && item.ownerDisplayName;
        return <Box style={{ overflowWrap: 'anywhere' }}>
          {name && <Text size="sm" fw={600}><bdi>{name}</bdi></Text>}
          <Text size="sm" c={name ? 'dimmed' : undefined}>{item.ownerType} · <bdi>{item.ownerId}</bdi></Text>
        </Box>;
      },
    },
    {
      key: 'permissions',
      header: 'Permissions',
      align: 'right',
      render: (item) => (
        <Text size="sm">{item.permissionCount}</Text>
      ),
    },
    { key: 'status', header: 'Status', render: (item) => <StatusBadge status={item.status} /> },
  ];

  return (
    <div>
      <PageHeader title="Application permissions" />

      <FilterToolbar
        noun="applications"
        search={search}
        onSearch={(value) => { setSearch(value); setPage(1); }}
        rows={pageSize}
        onRows={changePageSize}
        count={query.data?.totalCount}
      />
      {canWrite && <Button mb="md" leftSection={<Icon name="plus" size={16} />} onClick={registerControls.open}>
        Register permission manifest
      </Button>}

      <PagedTable
        query={query}
        page={page}
        pageSize={pageSize}
        onPageChange={setPage}
        columns={columns}
        rowLabel={(item) => `Open ${item.displayName}`}
        focusRowKey={focusRowKey}
        rowLink={rowLink}
        emptyIcon="list-checks"
        emptyTitle="No registered applications"
      />

      {registerOpened && <RegisterManifestModal onClose={registerControls.close} />}
    </div>
  );
}
