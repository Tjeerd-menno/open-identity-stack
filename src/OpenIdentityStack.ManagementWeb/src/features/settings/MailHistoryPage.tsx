import { useState } from 'react';
import { Alert, Badge, Button, Drawer, Group, Loader, Pagination, Select, Stack, Table, Text } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { formatDateTime } from '@/lib/format';

type Delivery = Awaited<ReturnType<typeof api.settings.getMailHistory>>['items'][number];
const colors = { pending: 'blue', sent: 'teal', failed: 'red', skipped: 'gray' };
const filters = [
  { value: 'all', label: 'All statuses' },
  { value: 'failed', label: 'Failed' },
  { value: 'pending', label: 'Pending' },
  { value: 'sent', label: 'Sent' },
  { value: 'skipped', label: 'Skipped' },
];

export default function MailHistoryPage() {
  const cache = useQueryClient();
  const [filter, setFilter] = useState('all');
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<string>();
  const history = useQuery({
    queryKey: ['mail-history', filter, page],
    queryFn: () => api.settings.getMailHistory(filter === 'all' ? '' : filter, page),
    refetchInterval: 15_000,
  });
  const retry = useMutation({
    mutationFn: (item: Delivery) => api.settings.retryMail(item.id, item.failures),
    onSuccess: () => {
      notifications.show({ message: 'Retry queued for the next delivery cycle.', color: 'teal' });
      setSelected(undefined);
    },
    onSettled: () => cache.invalidateQueries({ queryKey: ['mail-history'] }),
  });
  const data = history.data;
  const item = data?.items.find(row => row.id === selected);
  const pages = data ? Math.ceil(data.total / data.pageSize) : 0;

  return <Stack gap="lg">
    <PageHeader title="Email delivery history" description="Sent means the SMTP relay accepted the email. Inbox delivery is unconfirmed."
      actions={<Button component={Link} to="/settings/email" variant="default">Email settings</Button>} />
    <Group justify="space-between">
      <Select aria-label="Delivery status" data={filters} value={filter} allowDeselect={false}
        onChange={value => { setFilter(value ?? 'all'); setPage(1); setSelected(undefined); }} />
      <Group>
        <Text size="sm" c="dimmed">Updates every 15 seconds</Text>
        <Button variant="default" loading={history.isFetching} onClick={() => void history.refetch()}>Refresh</Button>
      </Group>
    </Group>
    {history.error && <Alert color="red" title="Unable to refresh history">{getApiErrorMessage(history.error)}</Alert>}
    {history.isLoading && <Loader />}
    {data && !data.enabled && <Alert color="yellow">Delivery is paused. Only test emails can be sent or retried.</Alert>}
    {data && <SectionCard title={`Deliveries (${data.total})`} description="Newest requests first. Inspect a delivery to see timing, errors and retry options.">
      <Stack>
        {data.items.length === 0 ? <Text c="dimmed">No deliveries on this page.</Text> :
          <Table.ScrollContainer minWidth={720}>
            <Table highlightOnHover verticalSpacing="sm">
              <Table.Thead><Table.Tr>
                {['Notification', 'Recipient', 'Status', 'Queued', ''].map(name => <Table.Th key={name}>{name}</Table.Th>)}
              </Table.Tr></Table.Thead>
              <Table.Tbody>
                {data.items.map(row => <Table.Tr key={row.id}>
                  <Table.Td>{row.kind}</Table.Td>
                  <Table.Td style={{ overflowWrap: 'anywhere', maxWidth: 310 }}>{row.recipient}</Table.Td>
                  <Table.Td><Badge variant="light" color={colors[row.status]}>{row.status}</Badge></Table.Td>
                  <Table.Td>{formatDateTime(row.queuedAt)}</Table.Td>
                  <Table.Td><Button variant="subtle" size="compact-sm" aria-label={`Inspect ${row.kind} for ${row.recipient}`}
                    onClick={() => { retry.reset(); setSelected(row.id); }}>Inspect</Button></Table.Td>
                </Table.Tr>)}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>}
        {(pages > 1 || page > 1) && <Pagination total={Math.max(page, pages)} value={page} onChange={setPage} />}
      </Stack>
    </SectionCard>}
    <Drawer opened={!!item} onClose={() => setSelected(undefined)} position="right" title="Delivery details">
      {item && <Stack>
        <Group justify="space-between">
          <Text fw={600}>{item.kind}</Text>
          <Badge color={colors[item.status]}>{item.status}</Badge>
        </Group>
        <Text style={{ overflowWrap: 'anywhere' }}>{item.recipient}</Text>
        {item.lastError && <Alert color={item.status === 'failed' ? 'red' : 'gray'}
          title={item.status === 'skipped' ? 'Reason skipped' : 'Last delivery error'}>{item.lastError}</Alert>}
        <Detail label="Queued" value={formatDateTime(item.queuedAt)} />
        {item.lastAttemptAt && <Detail label="Last attempt" value={formatDateTime(item.lastAttemptAt)} />}
        {item.sentAt && <Detail label="Accepted by relay" value={formatDateTime(item.sentAt)} />}
        <Detail label="Failed attempts" value={String(item.failures)} />
        {item.nextRetryAt && <Detail label="Next automatic retry" value={formatDateTime(item.nextRetryAt)} />}
        {item.requestId && <Detail label="Request ID" value={item.requestId} />}
        <Detail label="Delivery ID" value={item.id} />
        {item.status === 'failed' && (item.canRetry ?
          <Button loading={retry.isPending} disabled={!!history.error} onClick={() => retry.mutate(item)}>Retry delivery</Button> :
          <Text size="sm" c="dimmed">Check delivery settings and the recipient before retrying.</Text>)}
        {retry.error && <Alert color="red" title="Retry failed">{getApiErrorMessage(retry.error)}</Alert>}
      </Stack>}
    </Drawer>
  </Stack>;
}

function Detail({ label, value }: { label: string; value: string }) {
  return <div><Text size="xs" c="dimmed">{label}</Text><Text size="sm">{value}</Text></div>;
}
