import { Group, Skeleton, SimpleGrid, Stack, Text, ThemeIcon, UnstyledButton } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router';
import { Icon, type IconName } from '@/components/Icon';
import { PageHeader, SectionCard } from '@/components/primitives';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import {
  applicationsRead,
  auditLogsRead,
  groupsRead,
  providersRead,
  rolesRead,
  sessionsRead,
  usersRead,
} from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { formatRelativeTime } from '@/lib/format';

type DomainLink = { label: string; to: string; icon: IconName; permission: string };

const DOMAINS: DomainLink[] = [
  { label: 'Users', to: '/users', icon: 'users', permission: usersRead },
  { label: 'Roles', to: '/roles', icon: 'shield', permission: rolesRead },
  { label: 'Groups', to: '/groups', icon: 'users-round', permission: groupsRead },
  { label: 'Applications', to: '/applications', icon: 'app-window', permission: applicationsRead },
  { label: 'Sessions', to: '/sessions', icon: 'activity', permission: sessionsRead },
  { label: 'Identity providers', to: '/providers', icon: 'globe', permission: providersRead },
];

export function OverviewPage() {
  const auth = useAuth();
  const can = (permission: string) => hasPermission(auth.permissions, permission);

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
    queryKey: ['overview', 'providers'],
    queryFn: () => api.providers.getProviders(true),
    enabled: can(providersRead),
  });
  const auditQuery = useQuery({
    queryKey: ['overview', 'audit'],
    queryFn: () => api.audit.getAuditEntries({ page: 1, pageSize: 6 }),
    enabled: can(auditLogsRead),
  });

  const counts: Record<string, number | undefined> = {
    '/users': usersQuery.data?.totalCount,
    '/applications': appsQuery.data?.totalCount,
    '/sessions': sessionsQuery.data?.totalCount,
    '/providers': providersQuery.data?.length,
  };
  const visibleDomains = DOMAINS.filter((domain) => can(domain.permission));

  return (
    <div>
      <PageHeader title="Overview" />
      <SimpleGrid cols={{ base: 1, lg: visibleDomains.length && can(auditLogsRead) ? 2 : 1 }} spacing="lg" style={{ alignItems: 'start' }}>
        {visibleDomains.length > 0 && <SectionCard title="Administration">
          <Stack gap="xs">
            {visibleDomains.map((domain) => (
              <UnstyledButton
                key={domain.to}
                className="mw-domain-link"
                component={Link}
                to={domain.to}
                style={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: 12,
                  padding: 12,
                  borderRadius: 'var(--mantine-radius-md)',
                  border: '1px solid var(--mw-border)',
                }}
              >
                <ThemeIcon color="blue" radius="md" size={36} variant="light">
                  <Icon name={domain.icon} size={18} />
                </ThemeIcon>
                <Text fw={600} size="sm" style={{ flex: 1 }}>{domain.label}</Text>
                {domain.to in counts && <Group gap={4}>
                  <Text size="sm">{counts[domain.to] ?? '—'}</Text>
                  {domain.to === '/sessions' && <Text size="sm">active</Text>}
                </Group>}
                <Icon name="chevron-right" size={16} />
              </UnstyledButton>
            ))}
          </Stack>
        </SectionCard>}

        {can(auditLogsRead) && <SectionCard title="Recent activity">
          <Stack gap={0} aria-busy={auditQuery.isLoading}>
            {auditQuery.isLoading && Array.from({ length: 6 }, (_, index) => (
              <Group key={index} py="sm" gap="sm">
                <Skeleton width={32} height={32} />
                <Stack gap={6} style={{ flex: 1 }}>
                  <Skeleton height={16} width="65%" />
                  <Skeleton height={14} width="40%" />
                </Stack>
              </Group>
            ))}
            {(auditQuery.data?.items ?? []).map((entry, index, array) => (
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
                  <Text className="mw-mono" size="sm" truncate>
                    {entry.action}
                  </Text>
                  <Text c="dimmed" size="xs">
                    {entry.entityType} · {formatRelativeTime(entry.timestamp)}
                  </Text>
                </div>
              </Group>
            ))}
            {auditQuery.data?.items.length === 0 && (
              <Text c="dimmed" py="sm" size="sm">
                No recent activity.
              </Text>
            )}
          </Stack>
          {auditQuery.isError && <Text c="red">Could not load recent activity.</Text>}
        </SectionCard>}
      </SimpleGrid>
      {!visibleDomains.length && !can(auditLogsRead) && <Text>No overview data available.</Text>}
    </div>
  );
}
