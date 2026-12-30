/** Presentation helpers — relative time in lists, grouped numbers, initials. */

const RELATIVE_UNITS: Array<{ limit: number; divisor: number; unit: Intl.RelativeTimeFormatUnit }> = [
  { limit: 60, divisor: 1, unit: 'second' },
  { limit: 3600, divisor: 60, unit: 'minute' },
  { limit: 86400, divisor: 3600, unit: 'hour' },
  { limit: 604800, divisor: 86400, unit: 'day' },
  { limit: 2629800, divisor: 604800, unit: 'week' },
  { limit: 31557600, divisor: 2629800, unit: 'month' },
  { limit: Infinity, divisor: 31557600, unit: 'year' },
];

const relativeFormatter = new Intl.RelativeTimeFormat('en', { numeric: 'auto' });
// Use the audit time zone for absolute management timestamps, including expiry.
const dateTimeFormatter = new Intl.DateTimeFormat('en', {
  dateStyle: 'medium', timeStyle: 'medium', timeZone: 'UTC',
});

const DATE_TIME_CACHE_LIMIT = 512;
const dateTimeCache = new Map<string, string>();

export function formatRelativeTime(value: string | number | Date | null | undefined): string {
  if (value === null || value === undefined || value === '') {
    return 'Never';
  }

  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) {
    return '—';
  }

  const seconds = (date.getTime() - Date.now()) / 1000;
  const abs = Math.abs(seconds);
  let entry = RELATIVE_UNITS[RELATIVE_UNITS.length - 1];
  for (let i = 0; i < RELATIVE_UNITS.length; i++) {
    if (abs < RELATIVE_UNITS[i].limit) {
      entry = RELATIVE_UNITS[i];
      break;
    }
  }
  return relativeFormatter.format(Math.round(seconds / entry.divisor), entry.unit);
}

export function formatDateTime(value: string | number | Date | null | undefined): string {
  if (value === null || value === undefined || value === '') {
    return '—';
  }

  if (typeof value === 'string') {
    const cached = dateTimeCache.get(value);
    if (cached !== undefined) {
      return cached;
    }
  }

  const date = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(date.getTime())) {
    return '—';
  }

  const formatted = `${dateTimeFormatter.format(date)} UTC`;
  if (typeof value === 'string') {
    if (dateTimeCache.size >= DATE_TIME_CACHE_LIMIT) {
      const oldest = dateTimeCache.keys().next().value;
      if (oldest !== undefined) {
        dateTimeCache.delete(oldest);
      }
    }
    dateTimeCache.set(value, formatted);
  }
  return formatted;
}

function isWhitespace(char: string, code: number): boolean {
  if (code <= 32) {
    return code === 32 || (code >= 9 && code <= 13);
  }
  return code >= 160 && /\s/.test(char);
}

export function getInitials(name: string): string {
  let first = '';
  let second = '';
  let inWord = false;

  for (let i = 0; i < name.length; i++) {
    const char = name[i];
    const space = isWhitespace(char, name.charCodeAt(i));
    if (space) {
      inWord = false;
    } else if (!inWord) {
      inWord = true;
      if (!first) {
        first = char.toUpperCase();
      } else {
        second = char.toUpperCase();
        break;
      }
    }
  }

  return first + second;
}
