import { expect, it } from 'vitest';
import { templateDiff } from './templateDiff';

it.each([
  ['', 'new text'], ['old text', ''], ['same', 'same'],
  ['start\n\nend', 'start\nend'], ['a b '.repeat(1000), 'c d '.repeat(1000)],
  ['Hello {{request_id}} 👋', 'Hello {{duration_minutes}} 👋'],
])('preserves both original strings when comparing version text (%#)', (left, right) => {
  const diff = templateDiff(left, right);
  expect(diff.left.map(part => part.text).join('')).toBe(left);
  expect(diff.right.map(part => part.text).join('')).toBe(right);
});

it('highlights whole placeholders without marking the surrounding wording', () => {
  const { left, right } = templateDiff('Open {{review_url}} now', 'Open {{account_url}} now');
  expect(left.filter(part => part.changed)).toEqual([{ text: '{{review_url}}', changed: true, start: 5 }]);
  expect(right.filter(part => part.changed)).toEqual([{ text: '{{account_url}}', changed: true, start: 5 }]);
});

it('isolates localized edits in long multi-paragraph templates', () => {
  const paragraphs = Array.from({ length: 12 }, (_, i) => `Paragraph ${i + 1} with {{request_id}} details.`);
  const before = paragraphs.join('\n\n');
  const after = paragraphs.map((p, i) => (i === 5 ? p.replace('details', 'summary') : p)).join('\n\n');
  const { left, right } = templateDiff(before, after);
  expect(left.map(part => part.text).join('')).toBe(before);
  expect(right.map(part => part.text).join('')).toBe(after);
  const start = after.indexOf('summary');
  expect(left.filter(part => part.changed)).toEqual([{ text: 'details', changed: true, start }]);
  expect(right.filter(part => part.changed)).toEqual([{ text: 'summary', changed: true, start }]);
});
