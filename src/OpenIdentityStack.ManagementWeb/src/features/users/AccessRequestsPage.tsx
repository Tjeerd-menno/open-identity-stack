import { Alert, Anchor, Badge, Button, Group, Loader, Stack, Text } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { formatDateTime } from '@/lib/format';

type Decision = { id: string; userId: string; decision: 'approve' | 'deny' };

export default function AccessRequestsPage() {
  const cache = useQueryClient();
  const queue = useQuery({
    queryKey: ['access-requests'],
    queryFn: api.users.getAccessRequests,
    refetchInterval: 60_000,
  });
  const review = useMutation({
    mutationFn: ({ id, decision }: Decision) => api.users.reviewAccessRequest(id, decision),
    onSuccess: (_, { userId, decision }) => {
      notifications.show({ message: decision === 'approve' ? 'Temporary access granted' : 'Request denied', color: 'green' });
      void cache.invalidateQueries({ queryKey: ['user', userId, 'roles'] });
      void cache.invalidateQueries({ queryKey: ['identity-health'] });
    },
    onSettled: () => cache.invalidateQueries({ queryKey: ['access-requests'] }),
  });

  return <Stack gap="lg">
    <PageHeader title="Access requests" description="Review pending requests, oldest first. Access starts at approval and expires automatically."
      actions={<Button variant="default" loading={queue.isFetching} onClick={() => void queue.refetch()}>Refresh</Button>} />
    {queue.isLoading && <Loader />}
    {queue.error && <Alert color="red" title="Could not refresh requests">{getApiErrorMessage(queue.error)}</Alert>}
    {review.error && <Alert color="red" title="Decision failed">{getApiErrorMessage(review.error)}</Alert>}
    {queue.data?.length === 0 && <Text c="dimmed">No pending requests.</Text>}
    {queue.data?.map(item => (
      <SectionCard key={item.id} title={item.role} description={`Requested ${formatDateTime(item.requestedAt)}`}>
        <Stack gap="sm">
          <Group>
            <Anchor component={Link} to={`/users/${item.userId}`}>{item.email}</Anchor>
            <Badge variant="light">{item.durationMinutes} minutes</Badge>
          </Group>
          <Text size="sm" c="dimmed">Requester’s justification</Text>
          <Text style={{ overflowWrap: 'anywhere' }}>{item.justification}</Text>
          <Group>
            <Anchor size="sm" component={Link} to={`/roles/${item.roleId}`}>Inspect role permissions</Anchor>
            {item.isOwn ? <Text size="sm">Another administrator must review your request.</Text> :
              <Group ml="auto">
                {(['deny', 'approve'] as const).map(decision => (
                  <Button key={decision} variant={decision === 'approve' ? 'filled' : 'outline'}
                    color={decision === 'approve' ? 'blue' : 'red'}
                    disabled={review.isPending || !!queue.error}
                    loading={review.isPending && review.variables.id === item.id && review.variables.decision === decision}
                    onClick={() => review.mutate({ id: item.id, userId: item.userId, decision })}>
                    {decision === 'approve' ? 'Approve' : 'Deny'}
                  </Button>
                ))}
              </Group>}
          </Group>
        </Stack>
      </SectionCard>
    ))}
  </Stack>;
}
