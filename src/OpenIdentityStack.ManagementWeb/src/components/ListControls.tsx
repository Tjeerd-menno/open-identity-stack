import { Group, Pagination, TextInput, Text } from '@mantine/core';
import type { UseQueryResult } from '@tanstack/react-query';
import { getApiErrorMessage, type PaginatedResponse } from '@/lib/api';
import { useDebouncedSearch } from '@/lib/useDebouncedSearch';
import { DataTable, type DataTableProps } from './DataTable';
import { Icon } from './Icon';
import { ErrorState } from './primitives';

export function SearchInput({
  value,
  onChange,
  placeholder = 'Search…',
  width = 320,
}: {
  value: string;
  onChange: (value: string) => void;
  placeholder?: string;
  width?: number | string;
}) {
  const [draft, setDraft] = useDebouncedSearch(value, onChange);
  return (
    <TextInput
      aria-label={placeholder}
      leftSection={<Icon name="search" size={16} />}
      placeholder={placeholder}
      value={draft}
      w={width}
      onChange={(event) => setDraft(event.currentTarget.value)}
    />
  );
}

type PageControls = {
  page: number;
  pageSize: number;
  onPageChange: (page: number) => void;
};

type PagedTableProps<T> = PageControls & Omit<DataTableProps<T>, 'rows' | 'getRowKey' | 'isLoading' | 'isRefreshing'> & {
  query: UseQueryResult<PaginatedResponse<T>>;
};

export function PagedTable<T extends { id: string }>({
  query, page, pageSize, onPageChange, ...table
}: PagedTableProps<T>) {
  if (query.isError) {
    return <ErrorState message={getApiErrorMessage(query.error)} onRetry={() => void query.refetch()} />;
  }

  return (
    <>
      <DataTable
        {...table}
        rows={query.data?.items ?? []}
        getRowKey={(row) => row.id}
        isLoading={query.isLoading}
        isRefreshing={query.isPlaceholderData}
      />
      <Pager
        page={page}
        pageSize={pageSize}
        totalCount={query.data?.totalCount ?? 0}
        totalPages={query.data?.totalPages ?? 0}
        onPageChange={onPageChange}
      />
    </>
  );
}

function Pager({
  page,
  pageSize,
  totalCount,
  totalPages,
  onPageChange,
}: PageControls & {
  totalCount: number;
  totalPages: number;
}) {
  if (totalPages <= 1) {
    return null;
  }
  const from = (page - 1) * pageSize + 1;
  const to = Math.min(page * pageSize, totalCount);
  return (
    <Group justify="space-between" mt="md" wrap="wrap">
      <Text c="dimmed" size="sm">
        {from.toLocaleString()}–{to.toLocaleString()} of {totalCount.toLocaleString()}
      </Text>
      <Pagination total={totalPages} value={page} onChange={onPageChange} size="sm" />
    </Group>
  );
}
