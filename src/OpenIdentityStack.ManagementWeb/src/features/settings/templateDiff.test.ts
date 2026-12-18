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
  expect(left.filter(part => part.changed)).toEqual([{ text: '{{review_url}}', changed: true }]);
  expect(right.filter(part => part.changed)).toEqual([{ text: '{{account_url}}', changed: true }]);
});
