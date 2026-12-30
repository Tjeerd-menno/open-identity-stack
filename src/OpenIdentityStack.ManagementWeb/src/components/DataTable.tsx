import { ActionIcon, Card, Center, Group, Skeleton, Stack, Table, Text, ThemeIcon } from '@mantine/core';
import { useEffect, useRef, type CSSProperties, type ReactNode } from 'react';
import { Link, type LinkProps } from 'react-router';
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
  focusRowKey?: string;
  onRowClick?: (row: T) => void;
  rowLink?: (row: T) => LinkProps;
  isLoading?: boolean;
  /** Previous page is still shown while the next one loads; rows are dimmed rather than replaced by skeletons. */
  isRefreshing?: boolean;
  emptyIcon?: IconName;
  emptyTitle?: string;
  minWidth?: number;
  unframed?: boolean;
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
  rowLink,
  rowLabel,
  focusRowKey,
  isLoading = false,
  isRefreshing = false,
  emptyIcon = 'search',
  emptyTitle = 'Nothing to show',
  minWidth = 720,
  unframed = false,
}: DataTableProps<T>) {
  if (!isLoading && !rows.length) {
    return (
      <Card withBorder={!unframed}>
        <Center py={48} role="status">
          <Stack align="center" gap="sm">
            <ThemeIcon color="gray" radius="md" size={44} variant="light">
              <Icon name={emptyIcon} size={22} />
            </ThemeIcon>
            <Text fw={600}>{emptyTitle}</Text>
          </Stack>
        </Center>
      </Card>
    );
  }
  const interactive = !!(rowLink || onRowClick);
  const headerStyle = {
    textTransform: 'uppercase' as const,
    letterSpacing: '0.04em',
    fontSize: 'var(--mantine-font-size-xs)',
    fontWeight: 600,
    color: 'var(--mw-text-muted)',
  };

  return (
    <Card withBorder={!unframed} padding={0} className="mw-table" style={{ '--table-min': `${minWidth}px` } as CSSProperties}>
      <div className="mw-table-scroll">
        <Table highlightOnHover={interactive} verticalSpacing="sm" horizontalSpacing="lg">
          <Table.Thead style={{ background: 'var(--mw-surface-sunken)' }}>
            <Table.Tr>
              {columns.map((column) => (
                <Table.Th key={column.key} style={{ textAlign: column.align, width: column.width, ...headerStyle }}>
                  {column.header}
                </Table.Th>
              ))}
              {interactive && <Table.Th w={48} px="xs" />}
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
                  {interactive && <Table.Td px="xs"><Skeleton width={28} height={28} /></Table.Td>}
                </Table.Tr>
              ))
            ) : (
              rows.map((row) => (
                <ActionRow key={getRowKey(row)} label={rowLabel?.(row) ?? getRowKey(row)}
                  autoFocus={focusRowKey === getRowKey(row)}
                  link={rowLink?.(row)}
                  onOpen={onRowClick ? () => onRowClick(row) : undefined}>
                  {columns.map((column) => (
                    <Table.Td key={column.key} data-label={column.header} data-actions={column.key === 'actions' || undefined}
                      style={{ textAlign: column.align }}>
                      {column.render(row)}
                    </Table.Td>
                  ))}
                </ActionRow>
              ))
            )}
          </Table.Tbody>
        </Table>
      </div>
    </Card>
  );
}

export function IdentityPlaceholder({ size, avatar }: { size?: number; avatar?: boolean }) {
  return (
    <Group gap="sm" wrap="nowrap">
      {!!size && <Skeleton height={size} width={size} radius={avatar ? 'xl' : 'md'} />}
      <Stack gap={6} style={{ flex: 1 }} justify="center" h={37}>
        <Skeleton height={14} width="65%" />
        <Skeleton height={12} width="85%" />
      </Stack>
    </Group>
  );
}

export function ActionRow({ children, label, onOpen, autoFocus, link }: {
  children: ReactNode; label: string; onOpen?: () => void; autoFocus?: boolean; link?: LinkProps;
}) {
  const pointer = useRef<{ x: number; y: number } | null>(null);
  const target = useRef<HTMLTableRowElement>(null);
  const anchor = useRef<HTMLAnchorElement>(null);
  useEffect(() => {
    const element = anchor.current ?? target.current;
    if (!autoFocus || !element) return;
    element.focus({ preventScroll: true });
    element.scrollIntoView({ block: 'center' });
  }, [autoFocus]);
  if (!onOpen && !link) return autoFocus
    ? <Table.Tr ref={target} tabIndex={-1} aria-current="true" bg="var(--mw-primary-light)">{children}</Table.Tr>
    : <Table.Tr>{children}</Table.Tr>;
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
        if (link) anchor.current?.click();
        else onOpen?.();
      }}>
      {children}
      <Table.Td px="xs" data-open>
        {link ? <ActionIcon component={Link} {...link} ref={anchor} variant="subtle" color="gray" aria-label={label}>
          <Icon name="chevron-right" size={16} />
        </ActionIcon> : <ActionIcon variant="subtle" color="gray" aria-label={label} autoFocus={autoFocus} onClick={onOpen}>
          <Icon name="chevron-right" size={16} />
        </ActionIcon>}
      </Table.Td>
    </Table.Tr>
  );
}
