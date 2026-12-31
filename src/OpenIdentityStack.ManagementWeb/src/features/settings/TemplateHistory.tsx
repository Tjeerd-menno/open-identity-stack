import { FieldPlaceholder } from '@/components/Loading';
import { useMemo, useState } from 'react';
import { Alert, Button, Divider, Group, Select, SimpleGrid, Stack, Text } from '@mantine/core';
import { useMutation, useQuery } from '@tanstack/react-query';
import { SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { formatDateTime } from '@/lib/format';
import { templateDiff, type Segment } from './templateDiff';

type Version = Awaited<ReturnType<typeof api.settings.getMailVersions>>[number];
type Template = Awaited<ReturnType<typeof api.settings.getMailTemplates>>[number];

type Props = {
  template: Template;
  dirty: boolean;
  onRestore: (saved: Template, number: number) => void;
  onClose: () => void;
};

function label(version: Version, current: Version) {
  const title = version.publishedAt ? formatDateTime(version.publishedAt) : 'Initial version';
  return `Version ${version.number} · ${title}${version.number === current.number ? ' (current)' : ''}`;
}

function useVersion(kind: Template['draft']['kind'], version?: Version) {
  return useQuery({
    queryKey: ['mail-version', kind, version?.number, version?.revision],
    queryFn: () => api.settings.getMailVersion(kind, version!.number),
    enabled: !!version,
    staleTime: Infinity,
  });
}

function useComparison({ template, dirty, onRestore }: Props) {
  const { kind, revision } = template.draft;
  const [from, setFrom] = useState<number>();
  const [to, setTo] = useState<number>();
  const versions = useQuery({
    queryKey: ['mail-versions', kind],
    queryFn: () => api.settings.getMailVersions(kind),
  });
  const rows = versions.data ?? [];
  const current = rows[0];
  const earlier = rows.find(row => row.number === from) ?? rows[1];
  const later = rows.find(row => row.number === to) ?? current;
  const before = useVersion(kind, earlier);
  const after = useVersion(kind, later);
  const stale = current && current.revision !== revision;
  const restore = useMutation({
    mutationFn: (source: Version) => api.settings.restoreMailVersion(kind, source.number, revision),
    onSuccess: (saved, source) => onRestore(saved, source.number),
    onError: () => { void versions.refetch(); },
  });
  const error = versions.error ?? before.error ?? after.error ?? restore.error;
  const disabled = dirty || stale || versions.isFetching || !!versions.error;
  return { versions, rows, current, earlier, later, setFrom, setTo, before, after, stale, restore, error, disabled };
}

export function TemplateHistory(props: Props) {
  const { dirty, onClose } = props;
  const { versions, rows, current, earlier, later, setFrom, setTo, before, after, stale, restore, error, disabled } = useComparison(props);
  return <SectionCard title="Version history" description="Restoring publishes a new version and keeps all previous edits.">
    <Stack gap="md">
      <Group justify="space-between">
        <Button variant="default" disabled={restore.isPending} onClick={onClose}>Back to editor</Button>
        {current && <Text size="sm">Current version {current.number}</Text>}
      </Group>
      {error && <Alert color="red">{getApiErrorMessage(error)}</Alert>}
      {dirty && <Alert color="yellow">Save or discard your edits before restoring a version.</Alert>}
      {stale && <Alert color="yellow">A newer version is available. Reload the editor before restoring.</Alert>}
      {versions.isLoading && <SimpleGrid cols={{ base: 1, md: 2 }} aria-busy>
        <FieldPlaceholder /><FieldPlaceholder />
      </SimpleGrid>}
      {current && !earlier && <Text c="dimmed">No earlier versions.</Text>}
      {current && earlier && <>
        <SimpleGrid cols={{ base: 1, md: 2 }}>
          <Stack gap="xs">
            <Select label="Earlier version" allowDeselect={false} searchable disabled={restore.isPending}
              data={rows.slice(1).map(row => ({ value: String(row.number), label: label(row, current) }))}
              value={String(earlier.number)} onChange={value => {
                restore.reset();
                setFrom(Number(value));
                if (Number(value) >= later.number) setTo(undefined);
              }} />
            <Attribution version={earlier} />
          </Stack>
          <Stack gap="xs">
            <Select label="Later version" allowDeselect={false} searchable disabled={restore.isPending}
              data={rows.filter(row => row.number > earlier.number).map(row => ({ value: String(row.number), label: label(row, current) }))}
              value={String(later.number)} onChange={value => { restore.reset(); setTo(Number(value)); }} />
            <Attribution version={later} />
          </Stack>
        </SimpleGrid>
        {(before.isLoading || after.isLoading) && <SimpleGrid cols={{ base: 1, md: 2 }} aria-busy>
          <FieldPlaceholder height={140} /><FieldPlaceholder height={140} />
        </SimpleGrid>}
        {before.data && after.data && <>
          <VersionComparison before={before.data} after={after.data} />
          <Group justify="space-between">
            <Text size="sm">Restore version {earlier.number} as version {current.number + 1}, replacing the published wording.</Text>
            <Button loading={restore.isPending} disabled={disabled}
              onClick={() => restore.mutate(earlier)}>Restore version {earlier.number}</Button>
          </Group>
        </>}
      </>}
    </Stack>
  </SectionCard>;
}

function Attribution({ version }: { version: Version }) {
  return <Text size="xs" c="dimmed" style={{ overflowWrap: 'anywhere' }}>
    {version.publishedBy ? `Published by ${version.publishedBy}` :
      version.revision === '00000000-0000-0000-0000-000000000000' ? 'Built-in wording' : 'Published before tracking began'}
    {version.restoredFrom && ` · Restored from version ${version.restoredFrom}`}
  </Text>;
}

function Comparison({ title, before, after }: { title: string; before: string; after: string }) {
  const { left, right } = useMemo(() => templateDiff(before, after), [before, after]);
  return <Stack gap="xs">
    <Group gap="xs"><Text fw={600}>{title}</Text>{before === after && <Text size="xs" c="dimmed">Unchanged</Text>}</Group>
    <SimpleGrid cols={{ base: 1, md: 2 }}>
      <Passage parts={left} removed />
      <Passage parts={right} removed={false} />
    </SimpleGrid>
  </Stack>;
}

function Passage({ parts, removed }: { parts: Segment[]; removed: boolean }) {
  const Tag = removed ? 'del' : 'ins';
  return <div>
    <Text size="xs" c="dimmed" mb={4}>{removed ? 'Earlier · removals' : 'Later · additions'}</Text>
    <Text component="div" size="sm" style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
      {parts.map(part => part.changed
        ? <Tag key={part.start} style={{ backgroundColor: removed ? 'var(--mantine-color-red-light)' : 'var(--mantine-color-teal-light)' }}>{part.text}</Tag>
        : part.text)}
    </Text>
  </div>;
}

function VersionComparison({ before, after }: { before: Template['defaults']; after: Template['defaults'] }) {
  return <>
    <Divider />
    {before.subject === after.subject && before.body === after.body && <Text size="sm" c="dimmed">Both versions have identical wording.</Text>}
    <Comparison title="Subject" before={before.subject} after={after.subject} />
    <Comparison title="Message body" before={before.body} after={after.body} />
    <Divider />
  </>;
}
