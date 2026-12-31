import { Drawer } from '@/components/Modal';
import { DataTable } from '@/components/DataTable';
import { useState } from 'react';
import { Alert, Button, Group, Pagination, Select, Stack, Text } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from 'react-router';
import { PageHeader, SectionCard, StatusBadge } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { formatDateTime } from '@/lib/format';

type Delivery = Awaited<ReturnType<typeof api.settings.getMailHistory>>['items'][number];
const filters = [
  { value: 'all', label: 'All statuses' },
  { value: 'failed', label: 'Failed' },
  { value: 'pending', label: 'Pending' },
  { value: 'sent', label: 'Sent' },
  { value: 'skipped', label: 'Skipped' },
];

export default function MailHistoryPage() {
  const [filter, setFilter] = useState('all');
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<Delivery>();
  const history = useMailHistory(filter, page);
  const retry = useRetryDelivery(() => setSelected(undefined));
  const data = history.data;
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
    {data && !data.enabled && <Alert color="yellow">Delivery is paused. Only test emails can be sent or retried.</Alert>}
    {(data || history.isLoading) && <SectionCard title={data?.total ? `Deliveries (${data.total})` : 'Deliveries'}>
      <Stack>
        {data?.items.length === 0 ? <EmptyHistory page={page} filter={filter} onFirst={() => setPage(1)}
          onClear={() => { setFilter('all'); setSelected(undefined); }} /> : <DataTable<Delivery> unframed rows={data?.items ?? []} isLoading={history.isLoading}
          getRowKey={row => row.id} rowLabel={row => `Inspect ${row.kind} for ${row.recipient}`}
          onRowClick={row => { retry.reset(); setSelected(row); }}
          columns={[
            { key: 'kind', header: 'Notification', render: row => row.kind },
            { key: 'recipient', header: 'Recipient', render: row => row.recipient },
            { key: 'status', header: 'Status', render: row => <StatusBadge status={row.status} /> },
            { key: 'queued', header: 'Queued', render: row => formatDateTime(row.queuedAt) },
          ]} />}
        {(pages > 1 || page > 1) && <Pagination total={Math.max(page, pages)} value={page} onChange={setPage} />}
      </Stack>
    </SectionCard>}
    <DeliveryDrawer selected={selected} history={history} retry={retry} onClose={() => setSelected(undefined)} />
  </Stack>;
}

function Detail({ label, value }: { label: string; value: string }) {
  return <div><Text size="xs" c="dimmed">{label}</Text><Text size="sm">{value}</Text></div>;
}

function useMailHistory(filter: string, page: number) {
  return useQuery({
    queryKey: ['mail-history', filter, page],
    queryFn: () => api.settings.getMailHistory(filter === 'all' ? '' : filter, page),
    refetchInterval: 15_000,
  });
}

function useRetryDelivery(onRetried: () => void) {
  const cache = useQueryClient();
  return useMutation({
    mutationFn: (item: Delivery) => api.settings.retryMail(item.id, item.failures),
    onSuccess: () => {
      notifications.show({ message: 'Retry queued for the next delivery cycle.', color: 'teal' });
      onRetried();
    },
    onSettled: () => cache.invalidateQueries({ queryKey: ['mail-history'] }),
  });
}

function DeliveryDrawer({ selected, history, retry, onClose }: {
  selected?: Delivery;
  history: ReturnType<typeof useMailHistory>;
  retry: ReturnType<typeof useRetryDelivery>;
  onClose: () => void;
}) {
  const data = history.data;
  const current = data?.items.find(row => row.id === selected?.id);
  const item = current ?? selected;
  return <Drawer opened={!!item} onClose={onClose} position="right" title="Delivery details">
    {item && <Stack>
      {(history.error || !current) ? <Alert color="orange" title="Showing earlier details">
        {history.error ? 'Could not refresh delivery history.' : 'This delivery is no longer on this page or may no longer match the filter.'}
        {' '}Retry is unavailable until the current delivery is verified.
        <Button mt="sm" variant="default" loading={history.isFetching} onClick={() => void history.refetch()}>Refresh history</Button>
      </Alert> : selected && current.status !== selected.status &&
        <Text size="sm" role="status">Delivery changed from {selected.status} to {current.status}.</Text>}
      <DeliveryDetails item={item} />
      {current && !history.error && current.status === 'failed' && (current.canRetry ?
        <Button loading={retry.isPending} disabled={history.isFetching} onClick={() => retry.mutate(current)}>Retry delivery</Button> :
        <Stack gap="xs">
          <Text size="sm">Manual retry is unavailable for this delivery.
            {!data?.enabled && ' Delivery is paused. Only test emails can be retried.'}
          </Text>
          {!current.lastError && <Text size="sm">No error details were recorded. If you need help, send support the delivery ID and queued time.</Text>}
          <Button component={Link} to="/settings/email" variant="default">Check email settings</Button>
        </Stack>)}
      {retry.error && <Alert color="red" title="Retry failed">{getApiErrorMessage(retry.error)}</Alert>}
    </Stack>}
  </Drawer>;
}

function DeliveryDetails({ item }: { item: Delivery }) {
  return <>
    <Group justify="space-between">
      <Text fw={600}>{item.kind}</Text>
      <StatusBadge status={item.status} />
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
  </>;
}

function EmptyHistory({ page, filter, onFirst, onClear }: {
  page: number;
  filter: string;
  onFirst: () => void;
  onClear: () => void;
}) {
  return <Group>
    <Text c="dimmed" role="status">{page > 1 ? 'No deliveries on this page.'
      : filter === 'all' ? 'No emails sent yet.' : `No ${filter} deliveries.`}</Text>
    {page > 1 ? <Button variant="default" onClick={onFirst}>First page</Button>
      : filter !== 'all' && <Button variant="default" onClick={onClear}>Clear filter</Button>}
  </Group>;
}
