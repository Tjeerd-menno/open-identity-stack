import { Modal } from '@/components/Modal';
import { Box, Button, Code, Group, Stack, Text, TextInput } from '@mantine/core';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useCallback, useState } from 'react';
import type { AuditEntry } from '@openidentitystack/admin-api-client';
import { IdentityPlaceholder, type Column } from '@/components/DataTable';
import { FilterToolbar } from '@/components/FilterToolbar';
import { PagedTable } from '@/components/ListControls';
import { Icon } from '@/components/Icon';
import { FieldRow, PageHeader, SectionCard } from '@/components/primitives';
import { api } from '@/lib/api';
import { formatDateTime } from '@/lib/format';

type AdvancedFilters = { from: string; to: string; userId: string; action: string; entityId: string };
const EMPTY_ADVANCED: AdvancedFilters = { from: '', to: '', userId: '', action: '', entityId: '' };

const AUDIT_COLUMNS: Column<AuditEntry>[] = [
  {
    key: 'action',
    header: 'Action',
    render: (entry) => (
      <Text className="mw-mono" fw={600} size="sm">
        {entry.action}
      </Text>
    ),
  },
  {
    key: 'entity',
    header: 'Entity',
    placeholder: <IdentityPlaceholder />,
    render: (entry) => (
      <Box style={{ minWidth: 0 }}>
        <Text size="sm">{entry.entityType}</Text>
        <Text c="dimmed" className="mw-mono" mt={4} size="xs" truncate>
          {entry.entityId}
        </Text>
      </Box>
    ),
  },
  {
    key: 'actor',
    header: 'Actor',
    render: (entry) => (
      <Text c="dimmed" className="mw-mono" size="sm">
        {entry.userId}
      </Text>
    ),
  },
  {
    key: 'when',
    header: 'When',
    align: 'right',
    render: (entry) => (
      <Text c="dimmed" size="sm">
        {formatDateTime(entry.timestamp)}
      </Text>
    ),
  },
];

// Isolated component so typing in the 5 advanced filter draft inputs does not
// re-render the 25–100 row audit table on every keystroke.
function AuditAdvancedFilters({
  hasApplied,
  onApply,
  onClear,
}: {
  hasApplied: boolean;
  onApply: (next: AdvancedFilters) => void;
  onClear: () => void;
}) {
  const [draft, setDraft] = useState<AdvancedFilters>(EMPTY_ADVANCED);

  const updateField = (field: keyof AdvancedFilters, value: string) => {
    setDraft((prev) => ({ ...prev, [field]: value }));
  };

  return (
    <Group align="flex-end" gap="sm" mb="md" wrap="wrap">
      <TextInput
        label="From"
        type="date"
        value={draft.from}
        w={150}
        onChange={(event) => updateField('from', event.currentTarget.value)}
      />
      <TextInput
        label="To"
        type="date"
        value={draft.to}
        w={150}
        onChange={(event) => updateField('to', event.currentTarget.value)}
      />
      <TextInput
        label="Action"
        placeholder="user.disabled"
        value={draft.action}
        w={170}
        onChange={(event) => updateField('action', event.currentTarget.value)}
      />
      <TextInput
        label="Actor (user ID)"
        placeholder="user id"
        value={draft.userId}
        w={170}
        onChange={(event) => updateField('userId', event.currentTarget.value)}
      />
      <TextInput
        label="Entity ID"
        placeholder="entity id"
        value={draft.entityId}
        w={170}
        onChange={(event) => updateField('entityId', event.currentTarget.value)}
      />
      <Button variant="default" onClick={() => onApply(draft)}>
        Apply
      </Button>
      {hasApplied && (
        <Button
          variant="subtle"
          color="gray"
          onClick={() => {
            setDraft(EMPTY_ADVANCED);
            onClear();
          }}
        >
          Clear
        </Button>
      )}
    </Group>
  );
}

export function AuditPage() {
  const [search, setSearch] = useState('');
  const [entity, setEntity] = useState('All');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(25);
  const changePageSize = (size: number) => { setPageSize(size); setPage(1); };
  const [applied, setApplied] = useState<AdvancedFilters>(EMPTY_ADVANCED);
  const [selected, setSelected] = useState<AuditEntry | null>(null);

  const query = useQuery({
    queryKey: ['audit-entries', { page, pageSize, search, entity, applied }],
    queryFn: () =>
      api.audit.getAuditEntries({
        page,
        pageSize,
        search: search || undefined,
        entityType: entity === 'All' ? undefined : entity,
        from: applied.from || undefined,
        // Append end-of-day time so that selecting 2026-06-30 includes all entries on that
        // date, not just those before midnight.
        to: applied.to ? `${applied.to}T23:59:59` : undefined,
        userId: applied.userId || undefined,
        action: applied.action || undefined,
        entityId: applied.entityId || undefined,
      }),
    placeholderData: keepPreviousData,
  });

  const applyAdvanced = useCallback((next: AdvancedFilters) => {
    setApplied(next);
    setPage(1);
  }, []);
  const clearAdvanced = useCallback(() => {
    setApplied(EMPTY_ADVANCED);
    setPage(1);
  }, []);
  const hasAdvanced = Object.values(applied).some(Boolean);

  return (
    <div>
      <PageHeader title="Audit" />

      <FilterToolbar
        noun="entries"
        search={search}
        onSearch={(value) => { setSearch(value); setPage(1); }}
        filters={[
          {
            key: 'entity',
            label: 'Entity',
            value: entity,
            options: ['All', 'User', 'Application', 'Role', 'Group', 'Session', 'Provider'],
            onChange: (value) => { setEntity(value); setPage(1); },
          },
        ]}
        rows={pageSize}
        onRows={changePageSize}
        count={query.data?.totalCount}
      />

      <AuditAdvancedFilters hasApplied={hasAdvanced} onApply={applyAdvanced} onClear={clearAdvanced} />

      <PagedTable
        query={query}
        page={page}
        pageSize={pageSize}
        onPageChange={setPage}
        onPageSizeChange={changePageSize}
        columns={AUDIT_COLUMNS}
        rowLabel={(entry) => `Open ${entry.action}`}
        onRowClick={(entry) => setSelected(entry)}
        emptyIcon="scroll-text"
        emptyTitle="No audit entries"
        minWidth={760}
      />

      <AuditDetailModal entry={selected} onClose={() => setSelected(null)} />
    </div>
  );
}

function AuditDetailModal({ entry, onClose }: { entry: AuditEntry | null; onClose: () => void }) {
  return (
    <Modal opened={entry !== null} onClose={onClose} title="Audit entry" centered size="lg">
      {entry && (
        <Stack gap="lg">
          <SectionCard title="Summary">
            <FieldRow label="Action" value={entry.action} mono />
            <FieldRow label="Entity" value={`${entry.entityType} · ${entry.entityId}`} mono />
            <FieldRow label="Actor" value={entry.userId} mono />
            <FieldRow label="When" value={formatDateTime(entry.timestamp)} last />
          </SectionCard>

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
