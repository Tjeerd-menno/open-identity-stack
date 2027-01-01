import { Alert, Badge, Button, Checkbox, Group, MultiSelect, NativeSelect, Stack, Text } from '@mantine/core';
import type { HealthFinding, HealthPreferences } from '@openidentitystack/admin-api-client';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router';
import { SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { formatDateTime } from '@/lib/format';
import { applicationPermissionsRead, applicationsRead, providersRead, rolesRead, systemManageSettings, systemViewMetrics } from '@/lib/generated-permissions';
import { coordinatorPermissions, hasEveryPermission, hasPermission, provisioningPermissions } from '@/lib/permissions';

const checks: Record<string, { label: string; guidance: string; reads: string[]; path?: string }> = {
  credentials: { label: 'Application credential', guidance: 'Rotate the credential, then retire the old one.', reads: [applicationsRead] },
  owners: { label: 'Registry owner', guidance: 'Assign an active owner or restore group membership.', reads: [applicationPermissionsRead] },
  providers: { label: 'Default provider', guidance: 'Review the default sign-in provider.', reads: [providersRead], path: '/providers' },
  directory: { label: 'Directory sync', guidance: 'Check the source schedule and provisioning history.', reads: provisioningPermissions, path: '/provisioning' },
  reviews: { label: 'Overdue access review', guidance: 'Review outstanding decisions and close the campaign.', reads: coordinatorPermissions, path: '/access-reviews' },
  mail: { label: 'Mail delivery', guidance: 'Check the relay and retry failed deliveries.', reads: [systemManageSettings], path: '/settings/email/history' },
  permissions: { label: 'Permission catalog', guidance: 'Check role grants against the active catalog.', reads: [rolesRead, applicationPermissionsRead], path: '/application-permissions' },
  issuer: { label: 'Issuer', guidance: 'Verify the HTTPS issuer and signing and encryption certificate rotation.', reads: [] },
  readiness: { label: 'Service readiness', guidance: 'Check the readiness endpoint and dependent services.', reads: [] },
};

function state(finding: HealthFinding) {
  if (finding.resolvedAt) return 'Resolved';
  if (finding.unknown) return 'Unknown';
  return finding.acknowledgedThreshold === finding.threshold ? 'Acknowledged' : 'Active';
}

function destination({ target, category }: HealthFinding) {
  if (category === 'credentials') {
    const [app, credential] = target.split('/');
    return `/applications/${encodeURIComponent(app)}?tab=credentials&credentialId=${encodeURIComponent(credential)}`;
  }
  if (category === 'owners') return `/application-permissions/${encodeURIComponent(target)}`;
  return checks[category].path;
}

export default function HealthAlerts() {
  const { permissions } = useAuth();
  const canRead = hasPermission(permissions, systemViewMetrics);
  const manage = canRead && hasPermission(permissions, systemManageSettings);
  const [filter, setFilter] = useState('Open');
  const [severity, setSeverity] = useState('All');
  const [edit, setEdit] = useState(false);
  const history = useQuery({
    queryKey: ['health-alerts', permissions], queryFn: () => api.settings.getHealthAlerts(),
    enabled: canRead, refetchInterval: 60_000,
  });
  const ack = useMutation({
    mutationFn: ({ id, threshold }: HealthFinding) => api.settings.acknowledgeHealthAlert(id, threshold),
    onSettled: () => history.refetch(),
  });
  if (!canRead) return null;
  const visible = (category: string) => !!checks[category] && hasEveryPermission(permissions, checks[category].reads);
  const samples = history.data?.observations.filter(item => visible(item.category)) ?? [];
  const last = samples.map(item => item.lastSuccess).filter(Boolean).sort().at(-1);
  const rows = history.data?.findings.filter(f => visible(f.category)
    && (filter === 'Open' ? !f.resolvedAt : state(f) === filter)
    && (severity === 'All' || severity === f.severity)) ?? [];
  return <SectionCard title="Health alerts" description={last ? `Last successful observation ${formatDateTime(last)}` : 'Waiting for a successful evaluation.'}>
    <Stack gap="md">
      {history.error && <Alert color="red" role="alert">Alert refresh failed. {last && 'Showing the previous observations.'}</Alert>}
      <Group align="end">
        <NativeSelect label="Finding status" data={['Open', 'Active', 'Acknowledged', 'Unknown', 'Resolved']}
          value={filter} onChange={event => setFilter(event.currentTarget.value)} />
        <NativeSelect label="Severity" data={['All', 'critical', 'warning']} value={severity}
          onChange={event => setSeverity(event.currentTarget.value)} />
        {manage && <Button variant="default" aria-expanded={edit} onClick={() => setEdit(!edit)}>Notification preferences</Button>}
      </Group>
      {manage && edit && <Notifications />}
      {samples.filter(s => s.unknown).map(s => <Alert color="orange" key={s.category}>
        {checks[s.category].label} unavailable. Last successful check {s.lastSuccess ? formatDateTime(s.lastSuccess) : 'unknown'}.
      </Alert>)}
      {ack.error && <Alert color="red" role="alert">{getApiErrorMessage(ack.error)}</Alert>}
      {history.data && !rows.length && <Text c="dimmed" role="status">No findings match these filters.</Text>}
      {rows.map(f => {
        const path = destination(f);
        const deliveries = manage ? history.data?.deliveries.filter(d => d.findingId === f.id) : [];
        return <Stack key={f.id} gap={4} style={{ overflowWrap: 'anywhere' }}>
          <Group gap="xs">
            <Badge color={f.resolvedAt ? 'teal' : f.severity === 'critical' ? 'red' : 'orange'}>{state(f)} · {f.severity}</Badge>
            <Text fw={600}>{checks[f.category].label} · {f.threshold}</Text>
          </Group>
          <Text size="sm">{f.target} · {checks[f.category].guidance}</Text>
          <Text size="sm" c="dimmed">First seen {formatDateTime(f.firstSeen)} · Last seen {formatDateTime(f.lastSeen)}
            {f.acknowledgedAt && ` · Acknowledged ${formatDateTime(f.acknowledgedAt)}`}
            {f.resolvedAt && ` · Resolved ${formatDateTime(f.resolvedAt)}`}</Text>
          {deliveries?.map((d, index) => <Text key={index} size="sm">Delivery {d.notice} · {d.status} · {d.failures} failures</Text>)}
          <Group>
            {path && <Link to={path}>Open {checks[f.category].label.toLowerCase()}</Link>}
            {manage && state(f) === 'Active' && <Button variant="light" disabled={ack.isPending}
              aria-label={`Acknowledge ${f.target}`} onClick={() => ack.mutate(f)}>Acknowledge</Button>}
          </Group>
        </Stack>;
      })}
    </Stack>
  </SectionCard>;
}

function Notifications() {
  const cache = useQueryClient();
  const preferences = useQuery({ queryKey: ['health-notifications'], queryFn: () => api.settings.getHealthNotifications() });
  const mail = useQuery({ queryKey: ['email-settings'], queryFn: () => api.settings.getEmailSettings() });
  const [draft, setDraft] = useState<HealthPreferences>();
  const save = useMutation({
    mutationFn: (input: HealthPreferences) => api.settings.saveHealthNotifications(input),
    onSuccess: result => { cache.setQueryData(['health-notifications'], result); setDraft(undefined); },
  });
  const current = draft ?? preferences.data;
  if (preferences.error || mail.error) return <Alert color="red">Unable to load notification settings.</Alert>;
  if (!current || !mail.data) return <Text>Loading notification settings…</Text>;
  return <Stack gap="sm">
    <Text size="sm">Choose recipients from <Link to="/settings/email">email settings</Link>. An empty selection disables notices.
      Mail relay problems appear only in the console.</Text>
    {!mail.data.enabled && <Alert color="orange">Email delivery is paused.</Alert>}
    <MultiSelect label="Categories" data={Object.entries(checks).filter(([id]) => id !== 'mail').map(([value, c]) => ({ value, label: c.label }))}
      value={current.categories} onChange={categories => setDraft({ ...current, categories })} />
    <MultiSelect label="Severities" data={['warning', 'critical']} value={current.severities}
      onChange={severities => setDraft({ ...current, severities })} />
    <MultiSelect label="Recipients" data={mail.data.administrators.map(address => address.toLowerCase())}
      value={current.recipients} onChange={recipients => setDraft({ ...current, recipients })} />
    <Checkbox label="Send recovery notices" checked={current.recovery}
      onChange={event => setDraft({ ...current, recovery: event.currentTarget.checked })} />
    {save.error && <Alert color="red">{getApiErrorMessage(save.error)}</Alert>}
    {save.isSuccess && !draft && <Text role="status">Notification preferences saved.</Text>}
    <Group><Button disabled={!draft} loading={save.isPending} onClick={() => save.mutate(current)}>Save preferences</Button></Group>
  </Stack>;
}
