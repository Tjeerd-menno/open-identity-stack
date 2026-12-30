import { Alert, Badge, Button, Group, Skeleton, Stack, Text } from '@mantine/core';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState, type MouseEvent, type ReactNode } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import { PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { formatDateTime } from '@/lib/format';
import { applicationsRead, applicationPermissionsRead, providersRead, rolesRead, usersRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';

const links: Record<string, { permission: string; path: string; label: string }> = {
  provider: { permission: providersRead, path: '/providers', label: 'Review providers' },
  credentials: { permission: applicationsRead, path: '/applications', label: 'Browse all applications' },
  permissions: { permission: applicationPermissionsRead, path: '/application-permissions', label: 'Review application permissions' },
};
const levels = {
  critical: { order: 0, label: 'Critical', color: 'red' },
  warning: { order: 1, label: 'Review', color: 'orange' },
  healthy: { order: 2, label: 'Healthy', color: 'teal' },
};

const pageSize = 20;
type CredentialStatus = 'expired' | 'expiring' | undefined;

function HealthDetails({ label, count, page, onChange, pending, children, open, onToggle }: {
  label: string; count: number; page: number; onChange: (page: number) => void; pending: boolean; children: ReactNode;
  open: boolean; onToggle: (open: boolean) => void;
}) {
  const summary = useRef<HTMLElement>(null);
  useEffect(() => {
    if (!pending && document.activeElement === summary.current) summary.current?.scrollIntoView({ block: 'start' });
  }, [pending]);
  const current = Math.min(page, Math.ceil(count / pageSize));
  function changePage(next: number) {
    onChange(next);
    summary.current?.focus({ preventScroll: true });
    summary.current?.scrollIntoView({ block: 'start' });
  }
  const pager = count > pageSize && <Group gap="xs">
    <Button variant="default" h={44} aria-label={`Previous ${label}`} disabled={pending || current === 1}
      onClick={() => changePage(current - 1)}>Previous</Button>
    <Button variant="default" h={44} aria-label={`Next ${label}`} disabled={pending || current * pageSize >= count}
      onClick={() => changePage(current + 1)}>Next</Button>
  </Group>;
  return <details open={open} onToggle={event => onToggle(event.currentTarget.open)}>
    <summary ref={summary} style={{ cursor: 'pointer', paddingBlock: 12, scrollMarginTop: 72 }}>
      {label[0].toUpperCase() + label.slice(1)} ({count})
    </summary>
    <Stack gap="sm" style={{ overflowWrap: 'anywhere' }}>
      {pager && <Group gap="xs">
        <Text size="sm" role="status">
          {pending ? 'Loading…' : `${(current - 1) * pageSize + 1}–${Math.min(current * pageSize, count)} of ${count}`}
        </Text>
        {pager}
      </Group>}
      {children}
      {pager}
    </Stack>
  </details>;
}

export default function IdentityHealthPage() {
  const { permissions } = useAuth();
  const { pathname, search, state } = useLocation();
  const navigate = useNavigate();
  const saved = state?.directory?.fromHealth ? state.directory : null;
  const [credentialPage, setCredentialPage] = useState<number>(saved?.credentialPage ?? 1);
  const [credentialStatus, setCredentialStatus] = useState<CredentialStatus>(saved?.credentialStatus);
  const [grantPage, setGrantPage] = useState<number>(saved?.grantPage ?? 1);
  const [credentialsOpen, setCredentialsOpen] = useState<boolean>(saved?.credentialsOpen ?? false);
  const [grantsOpen, setGrantsOpen] = useState<boolean>(saved?.grantsOpen ?? false);
  const refresh = useRef<HTMLButtonElement>(null);
  const restore = useRef<string | undefined>(saved?.rowId);
  const { data, error, isFetching, isPlaceholderData, refetch } = useQuery({
    queryKey: ['identity-health', credentialPage, grantPage, credentialStatus],
    queryFn: () => api.settings.getIdentityHealth(credentialPage, grantPage, credentialStatus),
    placeholderData: keepPreviousData,
    refetchInterval: 60_000,
  });
  const checks = [...(data?.checks ?? [])].sort((a, b) => levels[a.status].order - levels[b.status].order);
  const alerts = hasPermission(permissions, applicationsRead) ? data?.credentialAlerts : null;
  const alertCount = credentialStatus === 'expired' ? data?.expiredCredentialCount
    : credentialStatus === 'expiring' ? data?.expiringCredentialCount : data?.credentialCount;
  const alertList = useRef<HTMLDivElement>(null);
  function showAlerts(status: CredentialStatus) {
    setCredentialPage(1);
    setCredentialStatus(status);
    setCredentialsOpen(true);
    requestAnimationFrame(() => {
      const summary = alertList.current?.querySelector('summary');
      summary?.focus({ preventScroll: true });
      summary?.scrollIntoView({ block: 'start' });
    });
  }
  const grants = hasPermission(permissions, usersRead) && hasPermission(permissions, rolesRead) ? data?.temporaryGrants : null;
  useEffect(() => {
    if (!restore.current || isFetching) return;
    const target = document.getElementById(restore.current) ?? refresh.current;
    restore.current = undefined;
    target?.focus({ preventScroll: true });
    target?.scrollIntoView({ block: 'center' });
  }, [isFetching]);

  async function openRecord(event: MouseEvent<HTMLAnchorElement>) {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    const { id, pathname: path, search: tab } = event.currentTarget;
    const context = { directory: { fromHealth: true, credentialPage, credentialStatus, grantPage, credentialsOpen, grantsOpen, rowId: id } };
    await navigate(pathname + search, { replace: true, state: context });
    await navigate(path + tab, { state: context });
  }

  return <Stack gap="lg">
    <PageHeader title="Identity Health Center"
      actions={<Button ref={refresh} variant="default" loading={isFetching} onClick={() => void refetch()}>Refresh</Button>} />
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
              <div style={{ flex: '1 1 260px', minWidth: 0 }}>
                <Text fw={600} size="sm">{item.title}</Text>
                {item.id === 'credentials' && alerts && data.credentialCount > 0 &&
                  data.expiredCredentialCount != null && data.expiringCredentialCount != null ? <>
                  <Group gap="xs" my={4}>
                    <Button variant="default" size="sm" mih={44} disabled={!data.expiredCredentialCount || isPlaceholderData}
                      onClick={() => showAlerts('expired')}>{data.expiredCredentialCount} expired</Button>
                    <Button variant="default" mih={44} maw="100%" h="auto" py="xs" styles={{ label: { whiteSpace: 'normal', lineHeight: 1.35 } }}
                      disabled={!data.expiringCredentialCount || isPlaceholderData}
                      onClick={() => showAlerts('expiring')}>{data.expiringCredentialCount} expiring within 30 days</Button>
                  </Group>
                  <Text size="sm" c="dimmed">Review rotation before retiring old credentials.</Text>
                </> : <Text size="sm" c="dimmed">{item.detail}</Text>}
              </div>
              {link && hasPermission(permissions, link.permission) && !(item.id === 'credentials' && (alerts?.length || credentialStatus)) &&
                <Button component={Link} to={link.path} size="compact-sm" variant="subtle">{link.label}</Button>}
            </Group>;
          })}
        </Stack>
      </SectionCard>
      <SectionCard title="Affected records">
        {alerts && (alerts.length > 0 || credentialStatus) && <div ref={alertList}>
        <HealthDetails label={credentialStatus ? `${credentialStatus} credentials` : 'credential alerts'} count={alertCount ?? alerts.length}
          open={credentialsOpen} onToggle={setCredentialsOpen}
          page={credentialPage} onChange={setCredentialPage} pending={isPlaceholderData}>
          {credentialStatus && <Button variant="default" mih={44} w="fit-content" maw="100%" h="auto" py="xs"
            styles={{ label: { whiteSpace: 'normal', lineHeight: 1.35 } }} disabled={isPlaceholderData}
            onClick={() => showAlerts(undefined)}>All credential alerts ({data.credentialCount})</Button>}
          {isPlaceholderData ? <Text size="sm" role="status">Loading credentials…</Text> : !alerts.length
            ? <Text size="sm" role="status">No credentials match this filter.</Text>
            : alerts.map(alert => <Link key={alert.credentialId} id={`credential-${alert.credentialId}`} className="mw-health-record"
              to={`/applications/${alert.applicationId}?tab=credentials&credentialId=${encodeURIComponent(alert.credentialId)}`}
              onClick={event => void openRecord(event)}>
              <span>{alert.clientId} · …{(alert.thumbprint || alert.credentialId).slice(-8)}</span>
              <Text size="sm">{Date.parse(alert.expiresAt) <= Date.parse(data.checkedAt) ? 'Expired' : 'Expires'} {formatDateTime(alert.expiresAt)}</Text>
            </Link>)}
        </HealthDetails>
        </div>}
        {data.temporaryRoles === 0 ? <Text size="sm">No active temporary assignments.</Text> :
          grants?.length ? <HealthDetails label="temporary grants" count={data.temporaryRoles}
            open={grantsOpen} onToggle={setGrantsOpen}
            page={grantPage} onChange={setGrantPage} pending={isPlaceholderData}>
            {grants.map(grant => <Link key={`${grant.userId}-${grant.roleId}`} id={`grant-${grant.userId}-${grant.roleId}`}
              to={`/users/${grant.userId}?${new URLSearchParams({ tab: 'roles', roleId: grant.roleId, expectedExpiry: grant.expiresAt })}`}
              className="mw-health-record" onClick={event => void openRecord(event)}>
              <span>{grant.email}</span> · {grant.role}
              <Text size="sm">Expires {formatDateTime(grant.expiresAt)}</Text>
            </Link>)}
          </HealthDetails> : <Text size="sm">Temporary role assignments ({data.temporaryRoles}). {grants ? 'Refresh to check for changes.' : 'Assignment details require access to both users and roles.'}</Text>}
      </SectionCard>
    </>}
  </Stack>;
}
