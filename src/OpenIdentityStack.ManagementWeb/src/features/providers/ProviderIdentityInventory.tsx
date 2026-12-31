import { Button, Group, Skeleton, Stack, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';

export function ProviderIdentityInventory({ providerId }: { providerId: string }) {
  const [page, setPage] = useState(1);
  const inventory = useQuery({
    queryKey: ['identity-migration-inventory', providerId, page],
    queryFn: () => api.users.getIdentityMigrationInventory({ providerId, page, pageSize: 20 }),
  });
  return (
    <SectionCard title="Identity migration inventory" description="Quarantined links cannot sign in. Before migration, ask the user to sign in with a password or another provider in a private window. Verify that the same account opens.">
      {inventory.isPending ? <Stack aria-busy>
        <Skeleton height={20} width={125} />
        <Stack gap={4}><Skeleton height={22} width={160} /><Skeleton height={18} width="60%" /><Skeleton height={18} width="85%" /></Stack>
      </Stack> : inventory.isError ? <Text c="red">{getApiErrorMessage(inventory.error)}</Text> : (
        <Stack>
          <Text size="sm">{inventory.data.totalCount} linked users</Text>
          {inventory.data.items.map((user) => (
            <Stack key={user.userId} gap={4}>
              <Link to={`/users/${user.userId}`}>{user.displayName}</Link>
              <Text size="xs">User status: {user.status}</Text>
              <Text size="sm" c={user.migrationBlocked ? 'red' : 'dimmed'}>
                {user.migrationBlocked ? 'Migration blocked. Verify the identity link independently.' : 'No quarantined association'}
              </Text>
              {user.recoveryRequired && <Text size="sm" c="red">Verify the user’s identity and provide account recovery before migration.</Text>}
              <Text size="sm">{user.hasPasswordCredential ? 'Password configured' : 'No password'} · Providers to test ({user.candidateFederationProviderIds.length})</Text>
              {user.identities.filter((identity) => identity.providerId === providerId).map((identity) => (
                <Text key={identity.subjectId} size="xs">{identity.isQuarantined ? 'Quarantined' : 'Association evidence recorded'} · Evidence: {identity.associationEvidence}</Text>
              ))}
            </Stack>
          ))}
          {(page > 1 || inventory.data.totalCount > 20) && <Group>
            <Button variant="default" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous inventory page</Button>
            <Text size="sm">Page {page}</Text>
            <Button variant="default" disabled={page * 20 >= inventory.data.totalCount} onClick={() => setPage(page + 1)}>Next inventory page</Button>
          </Group>}
        </Stack>
      )}
    </SectionCard>
  );
}
