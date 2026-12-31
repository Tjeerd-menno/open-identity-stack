import { useEffect, useEffectEvent, useState } from 'react';

export const SEARCH_DEBOUNCE_MS = 300;

/**
 * Keeps a locally-typed draft that is only pushed to the parent (and therefore
 * the query key) after the user pauses, so list pages issue one request per
 * search term instead of one per keystroke. External resets of `value`
 * (e.g. "Clear all") are still reflected immediately.
 */
export function useDebouncedSearch(value: string, onChange: (value: string) => void, delay = SEARCH_DEBOUNCE_MS) {
  const [edit, setEdit] = useState<{ base: string; draft: string } | null>(null);
  if (edit && edit.base !== value) setEdit(null);
  const draft = edit?.draft ?? value;
  const publish = useEffectEvent(onChange);

  useEffect(() => {
    if (draft === value) return;
    const timer = setTimeout(() => publish(draft), delay);
    return () => clearTimeout(timer);
  }, [draft, value, delay]);

  return [draft, (next: string) => setEdit({ base: value, draft: next })] as const;
}
