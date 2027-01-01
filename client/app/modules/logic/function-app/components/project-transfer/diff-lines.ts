/** One row of a side-by-side diff: a left line, a right line, or both (null = no line on that side). */
export interface IDiffRow {
  kind: "same" | "del" | "add" | "mod";
  left: number | null;
  right: number | null;
  leftText: string;
  rightText: string;
}

/** A part of the diff: rows shown under a hunk header, or a run of unchanged rows hidden behind "Expand". */
export type DiffPart =
  | { kind: "hunk"; header: string; rows: IDiffRow[] }
  | { kind: "gap"; start: number; count: number };

/** A shorter unchanged run is shown: the "Expand" bar would hide next to nothing. */
const MIN_GAP = 4;

/** Above this many cells the middle part counts as fully changed (the diff stays fast on big files). */
const MAX_CELLS = 2_000_000;

const linesOf = (text: string | null) => {
  if (!text) return [];
  const lines = text.split("\n");
  return text.endsWith("\n") ? lines.slice(0, -1) : lines;
};

type Op = { kind: "same" | "del" | "add"; a?: number; b?: number };

const lcsOps = (
  a: readonly string[],
  b: readonly string[],
  aStart: number,
  bStart: number,
): Op[] => {
  const n = a.length;
  const m = b.length;
  if (n * m > MAX_CELLS) {
    return [
      ...a.map((_, i) => ({ kind: "del" as const, a: aStart + i })),
      ...b.map((_, j) => ({ kind: "add" as const, b: bStart + j })),
    ];
  }
  // lengths[i][j]: LCS length of a[i..] and b[j..], one flat array.
  const width = m + 1;
  const lengths = new Uint32Array((n + 1) * width);
  for (let i = n - 1; i >= 0; i -= 1) {
    for (let j = m - 1; j >= 0; j -= 1) {
      lengths[i * width + j] =
        a[i] === b[j]
          ? lengths[(i + 1) * width + j + 1] + 1
          : Math.max(lengths[(i + 1) * width + j], lengths[i * width + j + 1]);
    }
  }
  const ops: Op[] = [];
  let i = 0;
  let j = 0;
  while (i < n || j < m) {
    if (i < n && j < m && a[i] === b[j]) {
      ops.push({ kind: "same", a: aStart + i, b: bStart + j });
      i += 1;
      j += 1;
    } else if (j < m && (i >= n || lengths[i * width + j + 1] >= lengths[(i + 1) * width + j])) {
      ops.push({ kind: "add", b: bStart + j });
      j += 1;
    } else {
      ops.push({ kind: "del", a: aStart + i });
      i += 1;
    }
  }
  return ops;
};

const opsOf = (a: readonly string[], b: readonly string[]): Op[] => {
  let start = 0;
  while (start < a.length && start < b.length && a[start] === b[start]) start += 1;
  let endA = a.length;
  let endB = b.length;
  while (endA > start && endB > start && a[endA - 1] === b[endB - 1]) {
    endA -= 1;
    endB -= 1;
  }
  const head: Op[] = Array.from({ length: start }, (_, i) => ({ kind: "same", a: i, b: i }));
  const tail: Op[] = Array.from({ length: a.length - endA }, (_, k) => ({
    kind: "same",
    a: endA + k,
    b: endB + k,
  }));
  return [...head, ...lcsOps(a.slice(start, endA), b.slice(start, endB), start, start), ...tail];
};

/** Pairs a run of removed lines with the added lines after it (side by side), the rest stay one-sided. */
const pairRun = (
  dels: Op[],
  adds: Op[],
  a: readonly string[],
  b: readonly string[],
): IDiffRow[] => {
  const rows: IDiffRow[] = [];
  for (let k = 0; k < Math.max(dels.length, adds.length); k += 1) {
    const del = dels[k];
    const add = adds[k];
    let kind: IDiffRow["kind"] = "mod";
    if (!del) kind = "add";
    else if (!add) kind = "del";
    rows.push({
      kind,
      left: del ? del.a! + 1 : null,
      right: add ? add.b! + 1 : null,
      leftText: del ? a[del.a!] : "",
      rightText: add ? b[add.b!] : "",
    });
  }
  return rows;
};

/** The side-by-side rows from `before` (left) to `after` (right); a null side has no lines. */
export const splitRows = (before: string | null, after: string | null): IDiffRow[] => {
  const a = linesOf(before);
  const b = linesOf(after);
  const rows: IDiffRow[] = [];
  let dels: Op[] = [];
  let adds: Op[] = [];
  const flush = () => {
    rows.push(...pairRun(dels, adds, a, b));
    dels = [];
    adds = [];
  };
  for (const op of opsOf(a, b)) {
    if (op.kind === "same") {
      flush();
      rows.push({
        kind: "same",
        left: op.a! + 1,
        right: op.b! + 1,
        leftText: a[op.a!],
        rightText: b[op.b!],
      });
    } else if (op.kind === "del") {
      dels.push(op);
    } else {
      adds.push(op);
    }
  }
  flush();
  return rows;
};

const headerOf = (rows: readonly IDiffRow[]) => {
  const left = rows.filter((row) => row.left !== null);
  const right = rows.filter((row) => row.right !== null);
  return `@@ -${left[0]?.left ?? 0},${left.length} +${right[0]?.right ?? 0},${right.length} @@`;
};

/**
 * Hunks with `context` unchanged lines around each change; longer unchanged runs become gaps a reader can expand
 * (`expanded` holds the start rows of opened gaps). A file with no change is one gap.
 */
export const diffParts = (
  rows: readonly IDiffRow[],
  expanded: ReadonlySet<number>,
  context = 3,
): DiffPart[] => {
  const shown = rows.map(() => false);
  rows.forEach((row, index) => {
    if (row.kind === "same") return;
    for (
      let k = Math.max(0, index - context);
      k <= Math.min(rows.length - 1, index + context);
      k += 1
    )
      shown[k] = true;
  });
  const parts: DiffPart[] = [];
  let index = 0;
  while (index < rows.length) {
    const start = index;
    if (shown[index]) {
      while (index < rows.length && shown[index]) index += 1;
      parts.push({ kind: "hunk", header: "", rows: rows.slice(start, index) });
      continue;
    }
    while (index < rows.length && !shown[index]) index += 1;
    if (expanded.has(start) || index - start < MIN_GAP)
      parts.push({ kind: "hunk", header: "", rows: rows.slice(start, index) });
    else parts.push({ kind: "gap", start, count: index - start });
  }
  return mergeHunks(parts);
};

/** Neighbouring hunks (an expanded gap next to a hunk) become one, each with its header. */
const mergeHunks = (parts: DiffPart[]): DiffPart[] => {
  const merged: DiffPart[] = [];
  for (const part of parts) {
    const last = merged.at(-1);
    if (part.kind === "hunk" && last?.kind === "hunk") last.rows = [...last.rows, ...part.rows];
    else merged.push(part.kind === "hunk" ? { ...part, rows: [...part.rows] } : part);
  }
  return merged.map((part) =>
    part.kind === "hunk" ? { ...part, header: headerOf(part.rows) } : part,
  );
};
