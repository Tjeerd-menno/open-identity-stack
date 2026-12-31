import { Anchor, Button, Group, Skeleton, SimpleGrid, Stack, Text, ThemeIcon, UnstyledButton } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { activityLabel, useActivitySubject } from '@/features/audit/activity';
import { Link } from 'react-router';
import type { AuditEntry, IdentityHealthReport } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { visibleNavigation, type NavItem } from '@/lib/navigation';
import { PageHeader, SectionCard } from '@/components/primitives';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import {
  applicationsRead,
  auditLogsRead,
  providersRead,
  sessionsRead,
  systemViewMetrics,
  usersRead,
} from '@/lib/generated-permissions';
import { accessRequestPermissions, hasEveryPermission, hasPermission } from '@/lib/permissions';
import { formatRelativeTime } from '@/lib/format';

function ActivityLink({ entry }: { entry: AuditEntry }) {
  const { entityId: id, entityType: type, action } = entry;
  const subject = useActivitySubject(entry);
  return (
    <Anchor component={Link} size="sm" display="block" mih={44} style={{ overflowWrap: 'anywhere' }}
      to={`/audit-entries?${new URLSearchParams({ action, entityId: id })}`}>
      {activityLabel(action)} · {subject || id || type}
      <Text component="span" display="block" c="dimmed" size="xs">{formatRelativeTime(entry.timestamp)}</Text>
    </Anchor>
  );
}

function HealthSummary({ checks, failed }: { checks?: IdentityHealthReport['checks']; failed: boolean }) {
  if (failed || checks?.length === 0) return <Text fw={600}>Health report unavailable</Text>;
  if (!checks) return <Text fw={600}>Checking identity health…</Text>;
  const critical = checks.filter(check => check.status === 'critical');
  const warnings = checks.filter(check => check.status === 'warning');
  if (!critical.length && !warnings.length) return <Text fw={600}>All identity checks healthy</Text>;
  return <div style={{ minWidth: 0, overflowWrap: 'anywhere' }}>
    {critical.length > 0 && <Text c="red" size="xl" fw={700}>
      {critical.length} critical {critical.length === 1 ? 'check' : 'checks'} · {critical.map(check => check.title).join(', ')}
    </Text>}
    {warnings.length > 0 && <Text size={critical.length ? 'md' : 'lg'} fw={critical.length ? 400 : 600}>
      {warnings.length} {warnings.length === 1 ? 'warning' : 'warnings'} · {warnings.map(check => check.title).join(', ')}
    </Text>}
  </div>;
}

export function OverviewPage() {
  const auth = useAuth();
  const can = (permission: string) => hasPermission(auth.permissions, permission);
  const canReview = hasEveryPermission(auth.permissions, accessRequestPermissions);
  const canViewHealth = can(systemViewMetrics);
  const requests = useQuery({
    queryKey: ['access-requests'],
    queryFn: api.users.getAccessRequests,
    enabled: canReview,
    refetchInterval: 60_000,
  });
  const health = useQuery({
    queryKey: ['identity-health'],
    queryFn: () => api.settings.getIdentityHealth(),
    enabled: canViewHealth,
    refetchInterval: 60_000,
  });
  const reviewCount = requests.data?.filter(item => !item.isOwn).length;

  const usersQuery = useQuery({
    queryKey: ['overview', 'users'],
    queryFn: () => api.users.getUsers({ page: 1, pageSize: 1 }),
    enabled: can(usersRead),
  });
  const appsQuery = useQuery({
    queryKey: ['overview', 'applications'],
    queryFn: () => api.applications.getApplications({ page: 1, pageSize: 1 }),
    enabled: can(applicationsRead),
  });
  const sessionsQuery = useQuery({
    queryKey: ['overview', 'sessions'],
    queryFn: () => api.sessions.getSessions({ page: 1, pageSize: 1, status: 'Active' }),
    enabled: can(sessionsRead),
  });
  const providersQuery = useQuery({
    queryKey: ['providers'],
    queryFn: () => api.providers.getProviders(true),
    enabled: can(providersRead),
  });
  const auditQuery = useQuery({
    queryKey: ['overview', 'audit'],
    queryFn: () => api.audit.getAuditEntries({ page: 1, pageSize: 6 }),
    enabled: can(auditLogsRead),
  });

  const counts: Record<string, string | number> = {
    '/users': countLabel(usersQuery.isError, usersQuery.data?.totalCount),
    '/applications': countLabel(appsQuery.isError, appsQuery.data?.totalCount),
    '/sessions': countLabel(sessionsQuery.isError, sessionsQuery.data?.totalCount),
    '/providers': countLabel(providersQuery.isError, providersQuery.data?.length),
  };
  const failed = [usersQuery, appsQuery, sessionsQuery, providersQuery, auditQuery, requests, health]
    .filter(query => query.isEnabled && (query.isError || (query === health && health.data?.checks.length === 0)));
  const visibleDomains = visibleNavigation(auth.permissions).flatMap(group => group.links)
    .filter(item => !['/', '/identity-health', '/access-requests', '/audit-entries'].includes(item.to));

  const hasAccess = visibleDomains.length > 0 || can(auditLogsRead) || canReview || canViewHealth;
  return (
    <div>
      <PageHeader title="Overview" actions={failed.length > 0 && <Button variant="default"
        loading={failed.some(query => query.isFetching)} onClick={() => failed.forEach(query => void query.refetch())}>
        Retry unavailable data
      </Button>} />
      {(canReview || canViewHealth) && <Stack component="section" aria-label="Review and health" mb="xl" gap="md">
        {canReview && <RequestSummary count={reviewCount} failed={requests.isError} />}
        {canViewHealth && <Group gap="md" style={{ rowGap: 0 }}>
          <HealthSummary checks={health.data?.checks} failed={health.isError} />
          <Anchor component={Link} to="/identity-health" fw={600} py={{ base: 'sm', sm: 0 }}>Open health report</Anchor>
        </Group>}
      </Stack>}
      <SimpleGrid cols={{ base: 1, lg: visibleDomains.length && can(auditLogsRead) ? 2 : 1 }} spacing="lg" style={{ alignItems: 'start' }}>
        {visibleDomains.length > 0 && <AdministrationLinks visibleDomains={visibleDomains} counts={counts} />}
        {can(auditLogsRead) && <RecentActivity data={auditQuery.data} isLoading={auditQuery.isLoading} isError={auditQuery.isError} />}
      </SimpleGrid>
      {!hasAccess &&
        <Text>Your account has no management access. Contact your administrator to request access.</Text>}
    </div>
  );
}

function countLabel(failed: boolean, count?: number) {
  return failed ? 'Unavailable' : count ?? 'Loading…';
}

function RequestSummary({ count, failed }: { count?: number; failed: boolean }) {
  return <Group gap="md" style={{ rowGap: 0 }}>
    <Text size={count ? 'xl' : 'md'} fw={700}>{failed ? 'Request count unavailable' : count === undefined
      ? 'Loading requests…' : `${count} access ${count === 1 ? 'request' : 'requests'} awaiting your review`}</Text>
    <Anchor component={Link} to="/access-requests" fw={600} py={{ base: 'sm', sm: 0 }}>Open access requests</Anchor>
  </Group>;
}

function RecentActivity({ data, isLoading, isError }: {
  data?: { items: AuditEntry[] }; isLoading: boolean; isError: boolean;
}) {
  return <SectionCard title="Recent activity"
    right={<Anchor component={Link} to="/audit-entries" size="sm">Open audit</Anchor>}>
    <Stack gap={0} aria-busy={isLoading}>
      {isLoading && Array.from({ length: 6 }, (_, index) => (
        <Group key={index} py="sm" gap="sm">
          <Skeleton width={32} height={32} />
          <Stack gap={6} style={{ flex: 1 }}>
            <Skeleton height={16} width="65%" />
            <Skeleton height={14} width="40%" />
          </Stack>
        </Group>
      ))}
      {(data?.items ?? []).map((entry, index, array) => (
        <Group
          key={entry.id}
          align="flex-start"
          gap="sm"
          py="sm"
          wrap="nowrap"
          style={{ borderBottom: index === array.length - 1 ? undefined : '1px solid var(--mw-border)' }}
        >
          <ThemeIcon color="gray" radius="md" size={32} variant="light">
            <Icon name="scroll-text" size={16} />
          </ThemeIcon>
          <div style={{ minWidth: 0, flex: 1 }}>
            <ActivityLink entry={entry} />
          </div>
        </Group>
      ))}
      {data?.items.length === 0 && (
        <Text c="dimmed" py="sm" size="sm">
          No recent activity.
        </Text>
      )}
    </Stack>
    {isError && <Text c="red">Could not load recent activity.</Text>}
  </SectionCard>;
}

function AdministrationLinks({ visibleDomains, counts }: { visibleDomains: NavItem[]; counts: Record<string, string | number> }) {
  const counted = visibleDomains.filter(domain => domain.to in counts);
  const shortcuts = counted.length ? counted : visibleDomains;

  return <SectionCard title="Administration">
    <Stack gap={0}>
      {shortcuts.map((domain) => (
        <UnstyledButton
          key={domain.to}
          className="mw-domain-link"
          component={Link}
          to={domain.to}
          mih={{ base: 44, sm: 36 }}
          style={{
            display: 'flex',
            alignItems: 'center',
            gap: 12,
            padding: '6px 0',
            borderRadius: 'var(--mantine-radius-md)',
          }}
        >
          <Icon name={domain.icon} size={18} />
          <Text fw={600} size="sm" style={{ flex: 1 }}>{domain.label}</Text>
          {domain.to in counts && <Group gap={4}>
            <Text size="sm">{counts[domain.to]}</Text>
            {domain.to === '/sessions' && typeof counts[domain.to] === 'number' && <Text size="sm">active</Text>}
          </Group>}
          <Icon name="chevron-right" size={16} />
        </UnstyledButton>
      ))}
    </Stack>
  </SectionCard>;
}
