import type { ComboboxItem } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { useState } from 'react';

export function useAccessPicker() {
  const [search, setSearch] = useState('');
  const [selection, setSelection] = useState<{ option: ComboboxItem; query: string } | null>(null);
  // Mantine also emits the chosen label as search text. Keep the matching result page.
  const selected = selection?.option.label === search ? selection : null;
  const query = selected ? selected.query : search.trim();
  const [term] = useDebouncedValue(query, 250);
  return {
    term,
    searching: query !== term,
    id: selected?.option.value,
    input: {
      searchable: true,
      clearable: true,
      value: selection?.option.value ?? null,
      onSearchChange: setSearch,
      onChange: (_value: string | null, option: ComboboxItem | null) => setSelection(option ? { option, query: term } : null),
    },
  };
}
