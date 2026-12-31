import { Modal } from '@/components/Modal';
import { Autocomplete, Box, Button, Code, Group, Stack, Text, TextInput } from '@mantine/core';
import { useInViewport } from '@mantine/hooks';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useLocation, useSearchParams } from 'react-router';
import type { AuditEntry } from '@openidentitystack/admin-api-client';
import { IdentityPlaceholder, type Column } from '@/components/DataTable';
import { FilterToolbar } from '@/components/FilterToolbar';
import { PagedTable } from '@/components/ListControls';
import { Icon } from '@/components/Icon';
import { FieldRow, PageHeader } from '@/components/primitives';
import { api } from '@/lib/api';
import { activityLabel, useActivitySubject } from './activity';

type AdvancedFilters = { from: string; to: string; userId: string; action: string; entityId: string };
const EMPTY_ADVANCED: AdvancedFilters = { from: '', to: '', userId: '', action: '', entityId: '' };
const labels = { from: 'From (UTC)', to: 'To (UTC)', action: 'Action', userId: 'Actor (user ID)', entityId: 'Entity ID' };
const fields = Object.keys(labels) as Array<keyof AdvancedFilters>;
type AuditFilters = { search: string; entity: string; page: number; pageSize: number; applied: AdvancedFilters };

function auditTime(timestamp: string) {
  const date = new Date(timestamp);
  return Number.isNaN(date.getTime()) ? 'Unknown' : date.toISOString().slice(0, 19).replace('T', ' ') + ' UTC';
}

function AuditIdentity({ entry, actor = false }: { entry: AuditEntry; actor?: boolean }) {
  const { ref, inViewport } = useInViewport<HTMLDivElement>();
  const identity = actor ? { entityId: entry.userId, entityType: 'User' } : entry;
  const subject = useActivitySubject(identity, inViewport);
  const compact = subject && identity.entityId.length > 12;
  return <Box ref={ref} style={{ minWidth: 0 }}>
    {subject && <Text fw={600} size="sm">{subject}</Text>}
    {!actor && <Text size="sm">{entry.entityType}</Text>}
    <Text c="dimmed" className="mw-mono" size="xs">
      {compact && <span className="mw-audit-short">…{identity.entityId.slice(-8)}</span>}
      <span className={compact ? 'mw-audit-key' : undefined}>{identity.entityId}</span>
    </Text>
  </Box>;
}

const AUDIT_COLUMNS: Column<AuditEntry>[] = [
  {
    key: 'action',
    header: 'Action',
    render: (entry) => <>
      <Text fw={600} size="sm">{activityLabel(entry.action)}</Text>
      <Text c="dimmed" className="mw-mono mw-audit-key" size="xs">{entry.action}</Text>
    </>,
  },
  {
    key: 'entity',
    header: 'Entity',
    placeholder: <IdentityPlaceholder />,
    render: (entry) => <AuditIdentity entry={entry} />,
  },
  {
    key: 'actor',
    header: 'Actor',
    render: (entry) => <AuditIdentity entry={entry} actor />,
  },
  {
    key: 'when',
    header: 'When',
    align: 'right',
    render: (entry) => (
      <Text c="dimmed" size="sm">
        {auditTime(entry.timestamp)}
      </Text>
    ),
  },
];

// Isolated component so typing in the 5 advanced filter draft inputs does not
// re-render the 25–100 row audit table on every keystroke.
function AuditToolbar({
  filters,
  actions,
  update,
  count,
}: {
  filters: AuditFilters;
  actions: string[];
  update: (changes: Partial<AuditFilters>) => void;
  count?: number;
}) {
  const { applied, pageSize, entity, search } = filters;
  const [draft, setDraft] = useState<AdvancedFilters>(applied);
  const [advancedOpen, setAdvancedOpen] = useState(false);
  const catalog = useQuery({
    queryKey: ['audit-actions'],
    queryFn: api.audit.getAuditActions,
    enabled: advancedOpen,
    staleTime: 5 * 60_000,
  });
  const [previous, setPrevious] = useState(applied);
  const changed = fields.filter(key => previous[key] !== applied[key]);
  if (changed.length) {
    setPrevious(applied);
    // Applying an actor or entity from details must not erase unrelated draft fields.
    setDraft({ ...draft, ...Object.fromEntries(changed.map(key => [key, applied[key]])) });
  }
  const reversed = !!draft.to && draft.from > draft.to;
  const active = fields.filter(key => applied[key]);
  const pending = fields.some(key => draft[key] !== applied[key]);

  const updateField = (field: keyof AdvancedFilters, value: string) => {
    setDraft((prev) => ({ ...prev, [field]: value }));
  };

  return <>
    <FilterToolbar
      noun="entries"
      search={search}
      onSearch={search => update({ search })}
      filters={[
        {
          key: 'entity',
          label: 'Entity',
          value: entity,
          options: ['All', 'User', 'Application', 'Role', 'Group', 'Session', 'Provider'],
          onChange: entity => update({ entity }),
        },
      ]}
      rows={pageSize}
      onRows={pageSize => update({ pageSize })}
      count={count}
      hasExtraFilters={active.length > 0 || pending}
      onClearAll={() => {
        setDraft(EMPTY_ADVANCED);
        update({ search: '', entity: 'All', applied: EMPTY_ADVANCED });
      }}
    />
    <details onToggle={event => setAdvancedOpen(event.currentTarget.open)} style={{ marginBottom: 'var(--mantine-spacing-md)' }}>
      <summary style={{ cursor: 'pointer', paddingBlock: 10, overflowWrap: 'anywhere' }}>
        Advanced filters{active.length > 0 && ` · ${active.map(key => `${labels[key]} ${applied[key]}`).join(' · ')}`}
        {pending && ' · Changes not applied'}
      </summary>
      <Group align="flex-start" gap="sm" mt="sm" wrap="wrap">
        {fields.map(key => key === 'action' ? <Autocomplete key={key} label={labels.action}
          placeholder="Choose or enter a key"
          description={catalog.isError ? 'Only this page’s suggestions are available. You can enter any key.'
            : catalog.isLoading ? 'Loading recorded actions…' : 'Search recorded actions by name or key.'}
          data={[...new Set([...actions, ...(catalog.data ?? [])])]} value={draft.action} comboboxProps={{ keepMounted: false }}
          filter={({ options, search }) => options.filter(option => 'value' in option &&
            [option.value, activityLabel(option.value)].some(text => text.toLowerCase().includes(search.trim().toLowerCase())))}
          onChange={value => updateField('action', value)} w={{ base: '100%', sm: 220 }}
          renderOption={({ option }) => <Box style={{ overflowWrap: 'anywhere' }}>
            <Text size="sm">{activityLabel(option.value)}</Text>
            <Text c="dimmed" size="xs">{option.value}</Text>
          </Box>} /> : <TextInput key={key} label={labels[key]}
          type={key === 'from' || key === 'to' ? 'date' : 'text'}
          min={key === 'to' ? draft.from || undefined : undefined}
          error={key === 'to' && reversed ? 'Choose the start date or a later date.' : undefined}
          value={draft[key]} w={{ base: '100%', sm: 160 }} onChange={event => updateField(key, event.currentTarget.value)} />)}
        <Button variant="default" mt={{ base: 0, sm: '1.5rem' }} mih={{ base: 44, sm: 36 }}
          disabled={reversed} onClick={() => update({ applied: draft })}>Apply</Button>
      </Group>
    </details>
  </>;
}

export function AuditPage() {
  const { state } = useLocation();
  const [params, setParams] = useSearchParams();
  const filters: AuditFilters = state?.audit ?? {
    search: '', entity: 'All', page: 1, pageSize: 25,
    applied: { ...EMPTY_ADVANCED, action: params.get('action') ?? '', entityId: params.get('entityId') ?? '' },
  };
  const { search, entity, page, pageSize, applied } = filters;
  function update(changes: Partial<AuditFilters>) {
    const audit = { ...filters, page: 1, ...changes };
    // Keep inbound links valid, but never put operator-entered filters into the URL.
    const next = new URLSearchParams(params);
    if (audit.applied.action !== params.get('action')) next.delete('action');
    if (audit.applied.entityId !== params.get('entityId')) next.delete('entityId');
    setParams(next, { replace: true, state: { ...state, audit } });
  }
  const [selected, setSelected] = useState<AuditEntry | null>(null);

  const query = useQuery({
    queryKey: ['audit-entries', { page, pageSize, search, entity, applied }],
    queryFn: () =>
      api.audit.getAuditEntries({
        page,
        pageSize,
        search: search || undefined,
        entityType: entity === 'All' ? undefined : entity,
        from: applied.from ? `${applied.from}T00:00:00Z` : undefined,
        to: applied.to ? `${applied.to}T23:59:59.9999999Z` : undefined,
        userId: applied.userId || undefined,
        action: applied.action || undefined,
        entityId: applied.entityId || undefined,
      }),
    placeholderData: keepPreviousData,
  });

  return (
    <div>
      <PageHeader title="Audit" />

      <AuditToolbar filters={filters} update={update} count={query.data?.totalCount}
        actions={query.data?.items.map(entry => entry.action) ?? []} />

      <PagedTable
        query={query}
        page={page}
        pageSize={pageSize}
        onPageChange={page => update({ page })}
        columns={AUDIT_COLUMNS}
        rowLabel={entry => `Open ${activityLabel(entry.action)} · ${entry.entityType} ${entry.entityId} · ${auditTime(entry.timestamp)}`}
        onRowClick={(entry) => setSelected(entry)}
        emptyIcon="scroll-text"
        emptyTitle="No audit entries"
        minWidth={760}
      />

      <AuditDetailModal entry={selected} onClose={() => setSelected(null)} onFilter={(key, id) => {
        update({ applied: { ...applied, [key]: id } });
        setSelected(null);
      }} />
    </div>
  );
}

function AuditDetailModal({ entry, onClose, onFilter }: {
  entry: AuditEntry | null;
  onClose: () => void;
  onFilter: (field: 'userId' | 'entityId', id: string) => void;
}) {
  return (
    <Modal opened={entry !== null} onClose={onClose} title="Audit entry" centered size="lg">
      {entry && (
        <Stack gap="lg">
          <Box>
            <FieldRow label="Action" value={activityLabel(entry.action)} />
            <FieldRow label="Action key" value={entry.action} mono />
            <AuditSubject entry={entry} />
            <Group gap="xs" my="sm">
              {entry.userId && <Button variant="default" mih={44} onClick={() => onFilter('userId', entry.userId)}>Filter by this actor</Button>}
              {entry.entityId && <Button variant="default" mih={44} onClick={() => onFilter('entityId', entry.entityId)}>Filter by this entity</Button>}
            </Group>
            <FieldRow label="When" value={auditTime(entry.timestamp)} />
            <FieldRow label="Timestamp" value={entry.timestamp} mono last />
          </Box>

          {entry.details && (
            <Box>
              <Group gap={6} mb={6}>
                <Icon name="braces" size={15} color="var(--mw-text-muted)" />
                <Text fw={600} size="sm">Details</Text>
              </Group>
              <Code block>{entry.details}</Code>
            </Box>
          )}
          {entry.beforeState && (
            <Box>
              <Group gap={6} mb={6}>
                <Icon name="history" size={15} color="var(--mw-text-muted)" />
                <Text fw={600} size="sm">Before</Text>
              </Group>
              <Code block>{entry.beforeState}</Code>
            </Box>
          )}
          {entry.afterState && (
            <Box>
              <Group gap={6} mb={6}>
                <Icon name="git-compare" size={15} color="var(--mw-text-muted)" />
                <Text fw={600} size="sm">After</Text>
              </Group>
              <Code block>{entry.afterState}</Code>
            </Box>
          )}
          {!entry.details && !entry.beforeState && !entry.afterState && (
            <Text c="dimmed" size="sm">
              This entry has no recorded details or before/after state.
            </Text>
          )}
        </Stack>
      )}
    </Modal>
  );
}

function AuditSubject({ entry }: { entry: AuditEntry }) {
  const subject = useActivitySubject(entry);
  const actor = useActivitySubject({ entityId: entry.userId, entityType: 'User' });
  return <>
    <FieldRow label="Entity" value={subject ? `${entry.entityType} · ${subject}` : entry.entityType} />
    <FieldRow label="Entity ID" value={entry.entityId} mono />
    {actor && <FieldRow label="Actor" value={actor} />}
    <FieldRow label={actor ? 'Actor ID' : 'Actor'} value={entry.userId} mono />
  </>;
}
