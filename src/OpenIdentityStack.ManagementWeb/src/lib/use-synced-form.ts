import { useEffect } from 'react';
import type { UseFormReturnType } from '@mantine/form';

/**
 * Reseed when the server values or record ID changes. Identical refetches preserve edits,
 * but switching records must discard edits even when both records have the same values.
 */
export function useSyncedForm<T extends Record<string, unknown>>(
  form: UseFormReturnType<T>,
  values: T,
  recordId: string
): void {
  // Content comparison: the object identity differs on every render, the contents rarely do.
  const syncKey = JSON.stringify([recordId, values]);

  useEffect(() => {
    const [, next] = JSON.parse(syncKey) as [string, T];
    form.setValues(next);
    form.resetDirty(next);
    // `form` is intentionally omitted: Mantine returns a fresh object each render, so including
    // it would re-run this effect on every render and clobber whatever the user is typing.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [syncKey]);
}
