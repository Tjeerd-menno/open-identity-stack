import { ActionIcon, Box, Group, NativeSelect, Select, Text, TextInput } from '@mantine/core';
import { useDebouncedSearch } from '@/lib/useDebouncedSearch';
import { Icon } from './Icon';

export type ToolbarFilter = {
  key: string;
  label: string;
  value: string;
  options: string[];
  labels?: Record<string, string>;
  onChange: (value: string) => void;
};

type FilterToolbarProps = {
  noun: string;
  search: string;
  onSearch: (value: string) => void;
  filters?: ToolbarFilter[];
  rows: number;
  onRows: (rows: number) => void;
  count?: number;
  hasExtraFilters?: boolean;
  onClearAll?: () => void;
};

const ALL = 'All';

export function FilterToolbar({ noun, search, onSearch, filters = [], rows, onRows, count, hasExtraFilters, onClearAll }: FilterToolbarProps) {
  const applied = filters.filter((filter) => filter.value && filter.value !== ALL);
  const [draft, setDraft] = useDebouncedSearch(search, onSearch);

  return (
    <Box mb="md">
      <Group align="flex-end" gap="md" wrap="wrap">
        <Box style={{ flex: '1 1 240px', maxWidth: 320 }}>
          <Text c="dimmed" fw={600} mb={4} size="xs" tt="uppercase" style={{ letterSpacing: '0.03em' }}>
            Search
          </Text>
          <TextInput
            aria-label={`Search ${noun}`}
            leftSection={<Icon name="search" size={16} />}
            placeholder={`Search ${noun}…`}
            value={draft}
            onChange={(event) => setDraft(event.currentTarget.value)}
          />
        </Box>
        {filters.map((filter) => (
          <Box key={filter.key} style={{ minWidth: 150 }}>
            <Text c="dimmed" fw={600} mb={4} size="xs" tt="uppercase" style={{ letterSpacing: '0.03em' }}>
              {filter.label}
            </Text>
            <NativeSelect
              aria-label={filter.label}
              data={filter.options.map(value => ({ value, label: filter.labels?.[value] ?? value }))}
              value={filter.value}
              onChange={(event) => filter.onChange(event.currentTarget.value)}
            />
          </Box>
        ))}
        <Box style={{ flex: 1 }} />
        <Group gap="xs" align="center">
          <Text c="dimmed" size="sm">
            Rows
          </Text>
          <Select
            aria-label="Rows per page"
            allowDeselect={false}
            data={['10', '25', '50', '100']}
            value={String(rows)}
            w={84}
            onChange={(value) => value && onRows(Number(value))}
          />
          {typeof count === 'number' && (
            <Text c="dimmed" size="sm">
              {count} {count === 1 ? noun.replace(/ies$/, 'y').replace(/s$/, '') : noun}
            </Text>
          )}
        </Group>
      </Group>

      {(applied.length > 0 || draft || hasExtraFilters) && <Group align="center" gap="xs" mt="sm" wrap="wrap">
        {applied.length > 0 && (
          <>
            <Text c="dimmed" fw={500} size="sm">
              Filters
            </Text>
            {applied.map((filter) => (
              <Group
                key={filter.key}
                gap={6}
                wrap="nowrap"
                style={{
                  paddingLeft: 10,
                  background: 'var(--mw-primary-light)',
                  border: '1px solid var(--mw-border)',
                  borderRadius: 999,
                }}
              >
                <Text size="xs">
                  <Text component="span" c="dimmed">
                    {filter.label}:
                  </Text>{' '}
                  {filter.labels?.[filter.value] ?? filter.value}
                </Text>
                <ActionIcon
                  aria-label={`Clear ${filter.label}`}
                  color="gray"
                  size={44}
                  variant="transparent"
                  onClick={() => filter.onChange(ALL)}
                >
                  <Icon name="x" size={16} />
                </ActionIcon>
              </Group>
            ))}
          </>
        )}
        <Text
          component="button"
          mih={44}
          ml="xs"
          c="blue"
          fw={600}
          size="sm"
          style={{ background: 'none', border: 'none', cursor: 'pointer', padding: '0 4px' }}
          onClick={() => {
            setDraft('');
            onSearch('');
            applied.forEach(filter => filter.onChange(ALL));
            onClearAll?.();
          }}
        >
          Clear all
        </Text>
      </Group>}
    </Box>
  );
}
