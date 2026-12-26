import type { ReactNode } from 'react';
import { Group, Skeleton, Stack } from '@mantine/core';
import { SectionCard } from './primitives';

export function FieldPlaceholder({ height = 36 }: { height?: number }) {
  return <Stack gap={6}>
    <Skeleton height={16} width={110} />
    <Skeleton height={height} />
  </Stack>;
}

export function RowPlaceholders({ rows, columns, height = 24 }: { rows: number; columns: number; height?: number }) {
  return <Stack gap="xs" aria-busy aria-label="Loading rows">
    {Array.from({ length: rows }, (_, row) => (
      <Group key={row} wrap="nowrap" h={height} justify="space-between">
        {Array.from({ length: columns }, (_, column) => (
          <Skeleton key={column} height={15} width={`${75 / columns}%`} />
        ))}
      </Group>
    ))}
  </Stack>;
}

export function DetailPlaceholder({ title, avatar, meta, tabs, rows, columns = 2, children }: {
  title: string; avatar?: boolean; meta: number; tabs: number; rows: number; columns?: number; children?: ReactNode;
}) {
  return <div role="status" aria-label={`Loading ${title}`} aria-busy>
    <Skeleton width={150} height={36} mb="sm" />
    <Group mb="lg" wrap="nowrap">
      <Skeleton width={52} height={52} radius={avatar ? 'xl' : 'md'} />
      <Stack gap={6} style={{ flex: 1 }}>
        <Skeleton height={28} maw={240} />
        <Skeleton height={20} maw={180} />
      </Stack>
    </Group>
    {meta > 0 && <Group gap={40} mb="lg">
      {Array.from({ length: meta }, (_, i) => <Stack key={i} gap={6}>
        <Skeleton width={70} height={14} /><Skeleton width={98} height={26} />
      </Stack>)}
    </Group>}
    {tabs > 0 && <Group gap="xs" mb="lg">
      {Array.from({ length: tabs }, (_, i) => <Skeleton key={i} width={100} height={36} />)}
    </Group>}
    <SectionCard title={title}>
      {children}
      <RowPlaceholders rows={rows} columns={columns} height={36} />
    </SectionCard>
  </div>;
}
