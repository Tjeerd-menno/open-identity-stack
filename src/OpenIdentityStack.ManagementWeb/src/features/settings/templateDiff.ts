export type Segment = { text: string; changed: boolean; start: number };

// Cap the Myers edit-distance search so completely dissimilar long bodies stay fast
// and bounded in memory while realistic edits produce exact minimal diffs in O((N+M)·D).
const MAX_EDIT_DISTANCE = 1024;

function tokens(text: string) {
  return text.match(/\{\{[a-z_]+\}\}|[\p{L}\p{N}_]+|[^\S\n]+|./gsu) ?? [];
}

function append(parts: Segment[], text: string, changed: boolean) {
  if (!text) return;
  const last = parts.at(-1);
  if (last && last.changed === changed) last.text += text;
  else parts.push({ text, changed, start: last ? last.start + last.text.length : 0 });
}

type DiffOp = 0 | 1 | 2; // 0 = keep, 1 = delete from a, 2 = insert from b

function myersOps(a: string[], b: string[], start: number, n: number, m: number): DiffOp[] | null {
  const maxD = Math.min(n + m, MAX_EDIT_DISTANCE);
  const offset = maxD;
  const v = new Int32Array(2 * maxD + 1);
  const traces: Int32Array[] = [];

  for (let d = 0; d <= maxD; d++) {
    const stepTrace = new Int32Array(d + 1);
    let found = false;

    for (let k = -d; k <= d; k += 2) {
      let x: number;
      if (k === -d || (k !== d && v[offset + k - 1] < v[offset + k + 1])) {
        x = v[offset + k + 1];
      } else {
        x = v[offset + k - 1] + 1;
      }
      let y = x - k;
      while (x < n && y < m && a[start + x] === b[start + y]) {
        x++;
        y++;
      }
      v[offset + k] = x;
      stepTrace[(k + d) >> 1] = x;
      if (x >= n && y >= m) {
        found = true;
      }
    }

    traces.push(stepTrace);

    if (found) {
      const reversed: DiffOp[] = [];
      let x = n;
      let y = m;

      for (let step = d; step > 0; step--) {
        const prev = traces[step - 1];
        const k = x - y;
        const prevK =
          k === -step ||
          (k !== step && prev[(k - 1 + step - 1) >> 1] < prev[(k + 1 + step - 1) >> 1])
            ? k + 1
            : k - 1;
        const prevX = prev[(prevK + step - 1) >> 1];
        const prevY = prevX - prevK;

        while (x > prevX && y > prevY) {
          reversed.push(0);
          x--;
          y--;
        }
        if (x === prevX) {
          reversed.push(2);
          y--;
        } else {
          reversed.push(1);
          x--;
        }
      }

      while (x > 0 && y > 0) {
        reversed.push(0);
        x--;
        y--;
      }

      reversed.reverse();
      return reversed;
    }
  }

  return null;
}

// Keep placeholders intact. Use Myers O((N+M)·D) diff with an upper bound for dissimilar bodies.
export function templateDiff(before: string, after: string) {
  const left: Segment[] = [];
  const right: Segment[] = [];
  if (before === after) {
    append(left, before, false);
    append(right, after, false);
    return { left, right };
  }

  const a = tokens(before);
  const b = tokens(after);
  let start = 0;
  let endA = a.length;
  let endB = b.length;
  while (start < endA && start < endB && a[start] === b[start]) start++;
  while (endA > start && endB > start && a[endA - 1] === b[endB - 1]) {
    endA--;
    endB--;
  }

  const prefix = a.slice(0, start).join('');
  const suffix = a.slice(endA).join('');
  append(left, prefix, false);
  append(right, prefix, false);

  const n = endA - start;
  const m = endB - start;
  if (n === 0) {
    append(right, b.slice(start, endB).join(''), true);
  } else if (m === 0) {
    append(left, a.slice(start, endA).join(''), true);
  } else {
    const ops = myersOps(a, b, start, n, m);
    if (!ops) {
      append(left, a.slice(start, endA).join(''), true);
      append(right, b.slice(start, endB).join(''), true);
    } else {
      let i = start;
      let j = start;
      for (const op of ops) {
        if (op === 0) {
          append(left, a[i++], false);
          append(right, b[j++], false);
        } else if (op === 1) {
          append(left, a[i++], true);
        } else {
          append(right, b[j++], true);
        }
      }
    }
  }

  append(left, suffix, false);
  append(right, suffix, false);
  return { left, right };
}
