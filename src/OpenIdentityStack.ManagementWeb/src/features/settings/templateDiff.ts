export type Segment = { text: string; changed: boolean };

function tokens(text: string) {
  return text.match(/\{\{[a-z_]+\}\}|[\p{L}\p{N}_]+|[^\S\n]+|./gsu) ?? [];
}

function append(parts: Segment[], text: string, changed: boolean) {
  const last = parts.at(-1);
  if (last && last.changed === changed) last.text += text;
  else if (text) parts.push({ text, changed });
}

// Keep placeholders intact. Bound the longest-common-subsequence table for long, dissimilar bodies.
export function templateDiff(before: string, after: string) {
  const left: Segment[] = [];
  const right: Segment[] = [];
  const a = tokens(before);
  const b = tokens(after);
  let start = 0;
  let endA = a.length;
  let endB = b.length;
  while (start < endA && a[start] === b[start]) start++;
  while (endA > start && endB > start && a[endA - 1] === b[endB - 1]) {
    endA--;
    endB--;
  }
  const prefix = a.slice(0, start).join('');
  const suffix = a.slice(endA).join('');
  append(left, prefix, false);
  append(right, prefix, false);
  const rows = endA - start + 1;
  const cols = endB - start + 1;
  if (rows * cols > 500_000) {
    append(left, a.slice(start, endA).join(''), true);
    append(right, b.slice(start, endB).join(''), true);
  } else {
    const lengths = new Uint16Array(rows * cols);
    for (let i = endA - 1; i >= start; i--) {
      for (let j = endB - 1; j >= start; j--) {
        const pos = (i - start) * cols + j - start;
        lengths[pos] = a[i] === b[j] ? 1 + lengths[pos + cols + 1] : Math.max(lengths[pos + cols], lengths[pos + 1]);
      }
    }
    let i = start;
    let j = start;
    while (i < endA || j < endB) {
      const pos = (i - start) * cols + j - start;
      if (i < endA && j < endB && a[i] === b[j]) {
        append(left, a[i++], false);
        append(right, b[j++], false);
      } else if (j === endB || (i < endA && lengths[pos + cols] >= lengths[pos + 1])) {
        append(left, a[i++], true);
      } else {
        append(right, b[j++], true);
      }
    }
  }
  append(left, suffix, false);
  append(right, suffix, false);
  return { left, right };
}
