import { Box, Select, Text, type ComboboxItem } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import type { OwnerType } from '@openidentitystack/admin-api-client';
import { api } from '@/lib/api';
import { SEARCH_DEBOUNCE_MS } from '@/lib/useDebouncedSearch';

async function findPrincipals(isUser: boolean, search: string) {
  const params = { search, page: 1, pageSize: 10 };
  const result = isUser ? await api.users.getUsers(params) : await api.groups.getGroups(params);
  return {
    total: result.totalCount,
    options: result.items.map(item => ({
      value: item.id,
      label: 'name' in item ? item.name : [item.displayName, item.email].filter(Boolean).join(' · '),
    })),
  };
}

function searchStatus(query: string, pending: boolean, failed: boolean) {
  if (!query.trim()) return 'Type to search';
  if (pending) return 'Searching…';
  return failed ? 'Search unavailable. Try again or enter the ID.' : 'No matches';
}

export function PrincipalSearch({ type, selectedId, onSelect }: {
  type: OwnerType; selectedId?: string; onSelect: (id: string) => void;
}) {
  const [selected, setSelected] = useState<ComboboxItem | null>(null);
  const isUser = type.toLowerCase() === 'user';
  const [query, setQuery] = useState('');
  const [search] = useDebouncedValue(query.trim(), SEARCH_DEBOUNCE_MS);
  const current = !!search && search === query.trim();
  const directory = useQuery({
    queryKey: ['permission-owner-search', type, search],
    enabled: current,
    retry: false,
    queryFn: () => findPrincipals(isUser, search),
  });
  const matches = current && directory.isSuccess ? directory.data.options : [];
  return <Box style={{ minWidth: 0 }}>
    <Select searchable clearable value={null} label={isUser ? 'Find user' : 'Find group'}
      placeholder={isUser ? 'Search by name or email' : 'Search by name'}
      searchValue={query} onSearchChange={setQuery} onInput={() => onSelect('')}
      onChange={(id, item) => {
        setQuery('');
        setSelected(item);
        onSelect(id ?? '');
      }}
      data={matches} filter={({ options }) => options}
      description={current && (directory.data?.total ?? 0) > 10 ? 'Showing 10 results. Narrow the search to see others.' : undefined}
      nothingFoundMessage={searchStatus(query, !current || directory.isPending, directory.isError)}
      renderOption={({ option }) => <Box style={{ overflowWrap: 'anywhere' }}>
        <bdi>{option.label}</bdi>
        <Text size="xs" c="dimmed" className="mw-mono">{option.value}</Text>
      </Box>} />
    {selected && selected.value === selectedId && <Text size="sm" role="status" style={{ overflowWrap: 'anywhere' }}>
      Selected <bdi>{selected.label}</bdi>
    </Text>}
  </Box>;
}
