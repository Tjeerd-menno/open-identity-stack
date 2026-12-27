import {
  Alert,
  Avatar,
  Badge,
  Box,
  Button,
  Card,
  Group,
  Stack,
  Text,
  ThemeIcon,
  Title,
  type BadgeProps,
  type MantineColor,
} from '@mantine/core';
import type { ReactNode } from 'react';
import { Link } from 'react-router';
import { getInitials } from '@/lib/format';
import { Icon, type IconName } from './Icon';

/* ---------------- Page header ---------------- */
export function PageHeader({
  title,
  description,
  actions,
}: {
  title: string;
  description?: string;
  actions?: ReactNode;
}) {
  return (
    <Group align="flex-start" justify="space-between" gap="md" wrap="wrap" mb="lg">
      <Box>
        <Title order={1}>{title}</Title>
        {description && (
          <Text c="dimmed" mt={6} size="sm" maw={560}>
            {description}
          </Text>
        )}
      </Box>
      {actions && (
        <Group gap="sm" wrap="nowrap">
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
            <Text fw={700} size="md">
              {title}
            </Text>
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
    <Group
      align="center"
      justify="space-between"
      gap="lg"
      py="sm"
      style={{ borderBottom: last ? undefined : '1px solid var(--mw-border)' }}
      wrap="nowrap"
    >
      <Text c="dimmed" fw={500} size="sm" style={{ flexShrink: 0 }}>
        {label}
      </Text>
      <Text
        size="sm"
        ta="right"
        style={{ fontFamily: mono ? 'var(--mw-mono)' : undefined, wordBreak: 'break-all', minWidth: 0 }}
      >
        {value}
      </Text>
    </Group>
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
  if (!tone) return <Text component="span" size="sm">{status}</Text>;
  return (
    <Badge color={tone} variant="light" {...rest}>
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
  return (
    <Card padding="xl" mih={minHeight} style={{ display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
      <Stack align="center" gap="xs" ta="center">
        <ThemeIcon color={iconColor} radius="md" size={52} variant="light">
          <Icon name={icon ?? 'circle-alert'} size={26} />
        </ThemeIcon>
        <Text fw={700} mt="xs" size="lg">
          {title}
        </Text>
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
  return (
    <Button
      component={Link}
      to={to}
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
  description,
  badge,
  actions,
}: {
  icon?: IconName;
  avatarName?: string;
  color?: MantineColor;
  title: string;
  description?: string;
  badge?: ReactNode;
  actions?: ReactNode;
}) {
  return (
    <Group align="flex-start" justify="space-between" gap="md" mb="lg" wrap="wrap">
      <Group gap="md" wrap="nowrap">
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
            <Title order={1}>{title}</Title>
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
        <Group gap="sm" wrap="nowrap">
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

export function ErrorState({ title = 'Request failed', message, onRetry }: { title?: string; message: string; onRetry?: () => void }) {
  return (
    <Alert color="red" icon={<Icon name="circle-alert" size={18} />} title={title} variant="light">
      {message}
      {onRetry && <Box mt="xs"><Button size="xs" variant="default" onClick={onRetry}>Retry</Button></Box>}
    </Alert>
  );
}
