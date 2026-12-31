import { describe, expect, it } from 'vitest';
import { formatDateTime, formatRelativeTime, getInitials } from './format';

describe('getInitials', () => {
  it('takes the first letter of the first two words', () => {
    expect(getInitials('Ada Lovelace')).toBe('AL');
    expect(getInitials('grace brewster hopper')).toBe('GB');
  });

  it('handles a single name and irregular whitespace', () => {
    expect(getInitials('madonna')).toBe('M');
    expect(getInitials('  Ada\t\n  Lovelace  ')).toBe('AL');
    expect(getInitials('   ')).toBe('');
  });
});

describe('formatRelativeTime', () => {
  it('returns "Never" for empty values', () => {
    expect(formatRelativeTime(null)).toBe('Never');
    expect(formatRelativeTime(undefined)).toBe('Never');
  });

  it('renders a relative minute string for recent times', () => {
    const fiveMinutesAgo = new Date(Date.now() - 5 * 60 * 1000);
    expect(formatRelativeTime(fiveMinutesAgo)).toMatch(/minute/);
  });

  it('renders an em-dash for invalid input', () => {
    expect(formatRelativeTime('not-a-date')).toBe('—');
  });
});

describe('formatDateTime', () => {
  it('identifies deadlines in the same time zone as audit entries', () => {
    const instant = formatDateTime('2027-01-02T03:04:05+02:00');
    expect(instant).toBe(formatDateTime('2027-01-02T01:04:05Z'));
    expect(instant).toMatch(/1:04:05.* UTC$/);
  });

  it('returns an em-dash for empty or invalid values', () => {
    expect(formatDateTime(null)).toBe('—');
    expect(formatDateTime('')).toBe('—');
    expect(formatDateTime('not-a-date')).toBe('—');
  });

  it('returns consistent cached output for repeated timestamp strings and handles eviction', () => {
    const iso = '2026-06-15T14:30:00Z';
    const expected = formatDateTime(new Date(iso));
    expect(formatDateTime(iso)).toBe(expected);
    expect(formatDateTime(iso)).toBe(expected);

    for (let i = 0; i < 600; i++) {
      const value = new Date(Date.UTC(2026, 0, 1, 0, i)).toISOString();
      expect(formatDateTime(value)).not.toBe('—');
    }
    expect(formatDateTime(iso)).toBe(expected);
  });
});
