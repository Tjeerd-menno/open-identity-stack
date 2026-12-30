import {
  Alert,
  Avatar,
  Badge,
  Box,
  Button,
  Card,
  Flex,
  Group,
  Stack,
  Text,
  ThemeIcon,
  Title,
  type BadgeProps,
  type MantineColor,
} from '@mantine/core';
import { useEffect, useRef, type ReactNode } from 'react';
import { Link, useLocation } from 'react-router';
import { getInitials } from '@/lib/format';
import { Icon, type IconName } from './Icon';

/* ---------------- Page header ---------------- */
function usePageHeading(directory = false) {
  const heading = useRef<HTMLHeadingElement>(null);
  const { pathname, state } = useLocation();
  const restoringRow = directory && !!state?.directory?.rowId;
  useEffect(() => {
    // On return the directory, including a cached table, restores its own row focus.
    if (restoringRow) return;
    heading.current?.focus({ preventScroll: true });
    document.documentElement.scrollTop = 0;
  }, [pathname, restoringRow]);
  return heading;
}

export function PageHeader({
  title,
  description,
  actions,
}: {
  title: string;
  description?: string;
  actions?: ReactNode;
}) {
  const heading = usePageHeading(true);
  return (
    <Group align="flex-start" justify="space-between" gap="md" wrap="wrap" mb="lg">
      <Box>
        <Title ref={heading} order={1} tabIndex={-1}>{title}</Title>
        {description && (
          <Text c="dimmed" mt={6} size="sm" maw={560}>
            {description}
          </Text>
        )}
      </Box>
      {actions && (
        <Group gap="sm">
          {actions}
        </Group>
      )}
    </Group>
  );
}

/* ---------------- Section card (titled bordered block) ---------------- */
export function SectionCard({
  title,
  description,
  right,
  danger,
  children,
}: {
  title?: string;
  description?: string;
  right?: ReactNode;
  danger?: boolean;
  children: ReactNode;
}) {
  return (
    <Card padding="lg" style={danger ? { borderColor: 'var(--mantine-color-red-filled)' } : undefined}>
      {(title || right) && (
        <Group align="flex-start" justify="space-between" gap="md" mb={description ? 4 : 'md'}>
          {title && (
            <Title order={2} size="md" fw={700}>
              {title}
            </Title>
          )}
          {right}
        </Group>
      )}
      {description && (
        <Text c="dimmed" mb="md" size="sm" maw={520}>
          {description}
        </Text>
      )}
      {children}
    </Card>
  );
}

/* ---------------- Definition row ---------------- */
export function FieldRow({ label, value, mono, last }: { label: string; value: ReactNode; mono?: boolean; last?: boolean }) {
  return (
    <Flex direction={{ base: 'column', xs: 'row' }}
      align={{ base: 'flex-start', xs: 'center' }}
      gap={{ base: 4, xs: 'lg' }}
      style={{ borderBottom: last ? undefined : '1px solid var(--mw-border)' }}
      py="sm"
      wrap="nowrap"
    >
      <Text c="dimmed" fw={500} size="sm" w={{ base: 'auto', xs: 'min(38%, 14rem)' }} style={{ flexShrink: 0, overflowWrap: 'anywhere' }}>
        {label}
      </Text>
      <Text
        size="sm"
        style={{ fontFamily: mono ? 'var(--mw-mono)' : undefined, overflowWrap: 'anywhere', minWidth: 0, maxWidth: '100%', userSelect: mono ? 'all' : undefined }}
      >
        {value}
      </Text>
    </Flex>
  );
}

/* ---------------- Status badge ---------------- */
const STATUS_COLORS: Record<string, MantineColor> = {
  disabled: 'gray',
  inactive: 'gray',
  pendingverification: 'yellow',
  pending: 'yellow',
  invited: 'blue',
  locked: 'orange',
  expired: 'yellow',
  loggedout: 'gray',
  revoked: 'red',
  error: 'red',
  failed: 'red',
  skipped: 'gray',
};

export function StatusBadge({ status, color, ...rest }: { status: string; color?: MantineColor } & BadgeProps) {
  const key = status.toLowerCase().replace(/\s+/g, '');
  const tone = color ?? STATUS_COLORS[key];
  const label = key === 'pendingverification' ? 'Pending verification' : key === 'loggedout' ? 'Logged out' : status;
  if (!tone) return <Text component="span" size="sm">{key === 'sent' ? 'Sent' : status}</Text>;
  return (
    <Badge color={tone} variant="light" fz="xs" {...rest}>
      {label}
    </Badge>
  );
}

/* ---------------- Centered system states ---------------- */
export function CenteredState({
  icon,
  iconColor = 'gray',
  title,
  text,
  actions,
  minHeight = 320,
}: {
  icon?: IconName;
  iconColor?: MantineColor;
  title: string;
  text?: string;
  actions?: ReactNode;
  minHeight?: number;
}) {
  const heading = usePageHeading();
  return (
    <Card padding="xl" mih={minHeight} style={{ display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
      <Stack align="center" gap="xs" ta="center">
        <ThemeIcon color={iconColor} radius="md" size={52} variant="light">
          <Icon name={icon ?? 'circle-alert'} size={26} />
        </ThemeIcon>
        <Title ref={heading} order={1} tabIndex={-1} mt="xs" size="lg">
          {title}
        </Title>
        {text && (
          <Text c="dimmed" maw={400} size="sm">
            {text}
          </Text>
        )}
        {actions && (
          <Group gap="sm" mt="sm">
            {actions}
          </Group>
        )}
      </Stack>
    </Card>
  );
}

/* ---------------- Back link ---------------- */
export function BackLink({ label, to }: { label: string; to: string }) {
  const { state } = useLocation();
  return (
    <Button
      component={Link}
      to={to}
      state={state?.directory ? state : undefined}
      variant="subtle"
      color="gray"
      size="sm"
      mb="sm"
      leftSection={<Icon name="arrow-left" size={15} />}
    >
      {label}
    </Button>
  );
}

/* ---------------- Detail header (entity icon + title + actions) ---------------- */
export function DetailHeader({
  icon,
  avatarName,
  color = 'blue',
  title,
  tabLabel,
  description,
  badge,
  actions,
}: {
  icon?: IconName;
  avatarName?: string;
  color?: MantineColor;
  title: string;
  tabLabel?: string;
  description?: string;
  badge?: ReactNode;
  actions?: ReactNode;
}) {
  const heading = usePageHeading();
  useEffect(() => {
    if (!tabLabel) return;
    const previous = document.title;
    const next = `${tabLabel} — OpenIdentityStack Management`;
    document.title = next;
    return () => {
      if (document.title === next) document.title = previous;
    };
  }, [tabLabel]);
  return (
    <Group align="flex-start" justify="space-between" gap="md" mb="lg" wrap="wrap">
      <Group gap="md" wrap="nowrap" maw="100%" style={{ overflowWrap: 'anywhere' }}>
        {avatarName ? (
          <Avatar color={color} name={avatarName} radius="xl" size={52}>
            {getInitials(avatarName)}
          </Avatar>
        ) : (
          <ThemeIcon color={color} radius="md" size={52} variant="light">
            <Icon name={icon ?? 'box'} size={26} />
          </ThemeIcon>
        )}
        <Box>
          <Group gap="sm">
            <Title ref={heading} order={1} tabIndex={-1}>{title}</Title>
            {badge}
          </Group>
          {description && (
            <Text c="dimmed" mt={4} size="sm">
              {description}
            </Text>
          )}
        </Box>
      </Group>
      {actions && (
        <Group gap="sm">
          {actions}
        </Group>
      )}
    </Group>
  );
}

/* ---------------- Meta strip (uppercase label + bold value) ---------------- */
export function MetaStrip({ items }: { items: Array<{ label: string; value: ReactNode }> }) {
  return (
    <Group gap={40} mb="lg" wrap="wrap">
      {items.map((item) => (
        <Box key={item.label}>
          <Text c="dimmed" fw={500} size="xs" tt="uppercase" style={{ letterSpacing: '0.04em' }}>
            {item.label}
          </Text>
          <Text fw={700} mt={3} size="lg">
            {item.value}
          </Text>
        </Box>
      ))}
    </Group>
  );
}

export function DetailError({ title, back, to, message, onRetry }: {
  title: string; back: string; to: string; message: string; onRetry: () => void;
}) {
  return <>
    <BackLink label={back} to={to} />
    <DetailHeader title={title} icon="circle-alert" color="red" />
    <ErrorState title={`Could not load ${title.toLowerCase()}`} message={message} onRetry={onRetry} />
  </>;
}

export function ErrorState({ title = 'Request failed', message, onRetry }: { title?: string; message: string; onRetry?: () => void }) {
  return (
    <Alert color="red" icon={<Icon name="circle-alert" size={18} />} title={title} variant="light">
      {message}
      {onRetry && <Box mt="xs"><Button size="xs" variant="default" onClick={onRetry}>Retry</Button></Box>}
    </Alert>
  );
}
