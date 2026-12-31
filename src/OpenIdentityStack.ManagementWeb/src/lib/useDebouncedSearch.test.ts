import { act, renderHook } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { SEARCH_DEBOUNCE_MS, useDebouncedSearch } from './useDebouncedSearch';

it('cancels a pending search when an external reset replaces the draft', () => {
  vi.useFakeTimers();
  try {
    const publish = vi.fn();
    const { result, rerender } = renderHook(value => useDebouncedSearch(value, publish), { initialProps: 'Ada' });
    act(() => result.current[1]('Adam'));
    rerender('');
    expect(result.current[0]).toBe('');
    act(() => { vi.advanceTimersByTime(SEARCH_DEBOUNCE_MS); });
    expect(publish).not.toHaveBeenCalled();
    rerender('Ada');
    expect(result.current[0]).toBe('Ada');
  } finally {
    vi.useRealTimers();
  }
});
