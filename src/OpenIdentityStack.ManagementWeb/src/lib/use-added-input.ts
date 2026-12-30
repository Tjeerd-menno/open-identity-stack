import { useLayoutEffect, useRef } from 'react';

/** Focus explicit additions without stealing focus on load, reset or refetch. */
export function useAddedInput(count: number) {
  const last = useRef<HTMLInputElement>(null);
  const pending = useRef(false);
  useLayoutEffect(() => {
    if (!pending.current) return;
    pending.current = false;
    last.current?.focus();
    last.current?.scrollIntoView({ block: 'center' });
  }, [count]);
  return {
    last,
    add(insert: () => void) {
      pending.current = true;
      insert();
    },
  };
}
