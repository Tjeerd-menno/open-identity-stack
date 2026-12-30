import { useState } from 'react';
import type { UseFormReturnType } from '@mantine/form';

export function useSyncedForm<T extends Record<string, string>>(
  form: UseFormReturnType<T>,
  values: T,
  recordId: string
) {
  const [source, setSource] = useState({ recordId, values });
  const fields = Object.keys(values) as (keyof T & string)[];
  const changed = fields.filter(key => values[key] !== source.values[key]);
  const conflict = recordId === source.recordId && changed.length > 0 && form.isDirty()
    && fields.some(key => form.values[key] !== values[key]);

  function apply(keepEdits: boolean) {
    const next = { ...values };
    if (keepEdits) {
      for (const key of fields) {
        if (form.isDirty(key)) next[key] = form.values[key];
      }
    }
    form.setValues(next);
    form.resetDirty(values);
    setSource({ recordId, values });
  }

  if (!conflict && (recordId !== source.recordId || changed.length)) apply(false);

  return conflict ? {
    changes: changed.map(key => ({ key, value: values[key] })),
    reload: () => apply(false),
    keepEdits: () => apply(true),
  } : null;
}
