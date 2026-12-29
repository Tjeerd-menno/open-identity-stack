import { useEffect, useRef } from 'react';
import type { UseFormReturnType } from '@mantine/form';

function areValuesEqual(left: unknown, right: unknown): boolean {
  if (Object.is(left, right)) return true;
  if (typeof left !== 'object' || typeof right !== 'object' || left === null || right === null) {
    return false;
  }
  if (Array.isArray(left) || Array.isArray(right)) {
    if (!Array.isArray(left) || !Array.isArray(right) || left.length !== right.length) {
      return false;
    }
    for (let i = 0; i < left.length; i++) {
      if (!areValuesEqual(left[i], right[i])) return false;
    }
    return true;
  }
  const leftObj = left as Record<string, unknown>;
  const rightObj = right as Record<string, unknown>;
  const leftKeys = Object.keys(leftObj);
  if (leftKeys.length !== Object.keys(rightObj).length) return false;
  for (let i = 0; i < leftKeys.length; i++) {
    const key = leftKeys[i];
    if (!Object.prototype.hasOwnProperty.call(rightObj, key) || !areValuesEqual(leftObj[key], rightObj[key])) {
      return false;
    }
  }
  return true;
}

/**
 * Reseed when the server values or record ID changes. Identical refetches preserve edits,
 * but switching records must discard edits even when both records have the same values.
 */
export function useSyncedForm<T extends Record<string, unknown>>(
  form: UseFormReturnType<T>,
  values: T,
  recordId: string
): void {
  const syncedRef = useRef<{ recordId: string; values: T } | null>(null);

  useEffect(() => {
    const previous = syncedRef.current;
    if (previous && previous.recordId === recordId && areValuesEqual(previous.values, values)) {
      return;
    }
    const snapshot = { ...values };
    syncedRef.current = { recordId, values: snapshot };
    form.setValues(snapshot);
    form.resetDirty(snapshot);
    // `form` is intentionally omitted: Mantine returns a fresh object each render, so including
    // it would re-run this effect on every render and clobber whatever the user is typing.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [recordId, values]);
}
