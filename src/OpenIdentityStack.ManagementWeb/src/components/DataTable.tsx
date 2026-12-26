import { ActionIcon, Card, Center, Group, Skeleton, Stack, Table, Text, ThemeIcon } from '@mantine/core';
import { useRef, type ReactNode } from 'react';
import { Icon, type IconName } from './Icon';

export type Column<T> = {
  key: string;
  header: string;
  align?: 'left' | 'center' | 'right';
  width?: number | string;
  placeholder?: ReactNode;
  render: (row: T) => ReactNode;
};

export type DataTableProps<T> = {
  columns: Column<T>[];
  rows: T[];
  getRowKey: (row: T) => string;
  rowLabel?: (row: T) => string;
  onRowClick?: (row: T) => void;
  isLoading?: boolean;
  /** Previous page is still shown while the next one loads; rows are dimmed rather than replaced by skeletons. */
  isRefreshing?: boolean;
  emptyIcon?: IconName;
  emptyTitle?: string;
  minWidth?: number;
};

/**
 * Full-width table inside a bordered card with an uppercase, letter-spaced
 * sunken header row — the design system's standard list surface.
 */
export function DataTable<T>({
  columns,
  rows,
  getRowKey,
  onRowClick,
  rowLabel,
  isLoading = false,
  isRefreshing = false,
  emptyIcon = 'search',
  emptyTitle = 'Nothing to show',
  minWidth = 720,
}: DataTableProps<T>) {
  const headerStyle = {
    textTransform: 'uppercase' as const,
    letterSpacing: '0.04em',
    fontSize: 'var(--mantine-font-size-xs)',
    fontWeight: 600,
    color: 'var(--mw-text-muted)',
  };

  return (
    <Card padding={0} style={{ overflow: 'hidden' }}>
      <Table.ScrollContainer minWidth={minWidth}>
        <Table highlightOnHover={!!onRowClick} verticalSpacing="sm" horizontalSpacing="lg">
          <Table.Thead style={{ background: 'var(--mw-surface-sunken)' }}>
            <Table.Tr>
              {columns.map((column) => (
                <Table.Th key={column.key} style={{ textAlign: column.align, width: column.width, ...headerStyle }}>
                  {column.header}
                </Table.Th>
              ))}
              {onRowClick && <Table.Th w={48} px="xs" />}
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody
            aria-busy={isLoading || isRefreshing || undefined}
            style={isRefreshing ? { opacity: 0.55, transition: 'opacity 150ms ease' } : { transition: 'opacity 150ms ease' }}
          >
            {isLoading ? (
              Array.from({ length: 5 }, (_, index) => (
                <Table.Tr key={index}>
                  {columns.map((column) => (
                    <Table.Td key={column.key}>
                      {column.placeholder ?? <Skeleton height={14} width={column.key === 'actions' ? 28 : '70%'} ml={column.align === 'right' ? 'auto' : undefined} />}
                    </Table.Td>
                  ))}
                  {onRowClick && <Table.Td px="xs"><Skeleton width={28} height={28} /></Table.Td>}
                </Table.Tr>
              ))
            ) : rows.length === 0 ? (
              <Table.Tr>
                <Table.Td colSpan={columns.length + (onRowClick ? 1 : 0)}>
                  <Center py={48}>
                    <Stack align="center" gap={6}>
                      <ThemeIcon color="gray" radius="md" size={44} variant="light">
                        <Icon name={emptyIcon} size={22} />
                      </ThemeIcon>
                      <Text fw={600} mt={4}>
                        {emptyTitle}
                      </Text>
                    </Stack>
                  </Center>
                </Table.Td>
              </Table.Tr>
            ) : (
              rows.map((row) => (
                <ActionRow key={getRowKey(row)} label={rowLabel?.(row) ?? getRowKey(row)}
                  onOpen={onRowClick ? () => onRowClick(row) : undefined}>
                  {columns.map((column) => (
                    <Table.Td key={column.key} style={{ textAlign: column.align }}>
                      {column.render(row)}
                    </Table.Td>
                  ))}
                </ActionRow>
              ))
            )}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Card>
  );
}

export function IdentityPlaceholder({ size, avatar }: { size?: number; avatar?: boolean }) {
  return (
    <Group gap="sm" wrap="nowrap">
      {size && <Skeleton height={size} width={size} radius={avatar ? 'xl' : 'md'} />}
      <Stack gap={6} style={{ flex: 1 }} justify="center" h={37}>
        <Skeleton height={14} width="65%" />
        <Skeleton height={12} width="85%" />
      </Stack>
    </Group>
  );
}

export function ActionRow({ children, label, onOpen }: { children: ReactNode; label: string; onOpen?: () => void }) {
  const pointer = useRef<{ x: number; y: number } | null>(null);
  if (!onOpen) return <Table.Tr>{children}</Table.Tr>;
  return (
    <Table.Tr className="mw-action-row"
      onPointerDown={event => { pointer.current = { x: event.clientX, y: event.clientY }; }}
      onClick={(event) => {
        const start = pointer.current;
        pointer.current = null;
        if (event.detail && start && Math.hypot(event.clientX - start.x, event.clientY - start.y) > 5) return;
        if (!(event.target instanceof Element) || !event.currentTarget.contains(event.target)) return;
        if (event.target.closest('a, button, input, select, textarea, label, summary, [role="button"], [role="link"], [contenteditable]')) return;
        const selection = window.getSelection();
        if (selection && !selection.isCollapsed && selection.rangeCount && selection.getRangeAt(0).intersectsNode(event.currentTarget)) return;
        onOpen();
      }}>
      {children}
      <Table.Td px="xs">
        <ActionIcon variant="subtle" color="gray" aria-label={label} onClick={onOpen}>
          <Icon name="chevron-right" size={16} />
        </ActionIcon>
      </Table.Td>
    </Table.Tr>
  );
}
