/**
 * Conflict blocks the server's three-way merge leaves in a file (`ThreeWayMerge.cs`):
 *
 *   <<<<<<< yours
 *   …your lines…
 *   ||||||| base
 *   …the common ancestor's lines…
 *   =======
 *   …their lines…
 *   >>>>>>> theirs
 */

export const MARKERS = {
  yours: "<<<<<<< yours",
  base: "||||||| base",
  split: "=======",
  theirs: ">>>>>>> theirs",
} as const;

export type Side = "yours" | "base" | "theirs";

export interface IConflictBlock {
  yours: string[];
  base: string[];
  theirs: string[];
}

/** A file as plain runs of lines and conflict blocks, in order. */
export type MergePart = { kind: "text"; lines: string[] } | ({ kind: "conflict" } & IConflictBlock);

const clean = (line: string) => line.replace(/\r$/, "");

type Section = Side | null;

/** Splits a merged file into text and conflict parts. An unterminated block is kept as text. */
export const parseConflicts = (content: string): MergePart[] => {
  const parts: MergePart[] = [];
  let text: string[] = [];
  let block: IConflictBlock | null = null;
  let section: Section = null;
  let raw: string[] = [];

  const flushText = () => {
    if (text.length) parts.push({ kind: "text", lines: text });
    text = [];
  };

  for (const original of content.split("\n")) {
    const line = clean(original);
    if (!block && line === MARKERS.yours) {
      flushText();
      block = { yours: [], base: [], theirs: [] };
      section = "yours";
      raw = [original];
      continue;
    }
    if (!block) {
      text.push(original);
      continue;
    }
    raw.push(original);
    if (line === MARKERS.base) section = "base";
    else if (line === MARKERS.split) section = "theirs";
    else if (line === MARKERS.theirs) {
      parts.push({ kind: "conflict", ...block });
      block = null;
      section = null;
    } else if (section) block[section].push(original);
  }
  if (block) text.push(...raw);
  flushText();
  return parts;
};

export const hasConflictMarkers = (content: string) => parseConflicts(content).some((part) => part.kind === "conflict");

export const conflictCount = (content: string) => parseConflicts(content).filter((part) => part.kind === "conflict").length;

/** The whole file as one side sees it (each block replaced by that side's lines). */
export const sideText = (parts: MergePart[], side: Side) =>
  parts.flatMap((part) => (part.kind === "text" ? part.lines : part[side])).join("\n");

/** Resolves every block: one side, or both (yours, then theirs). */
export const resolveAll = (parts: MergePart[], choice: "yours" | "theirs" | "both") =>
  parts
    .flatMap((part) => {
      if (part.kind === "text") return part.lines;
      return choice === "both" ? [...part.yours, ...part.theirs] : part[choice];
    })
    .join("\n");

/** A choice for one conflict block; null keeps the block (with its markers) for later. */
export type BlockChoice = "yours" | "theirs" | "both" | null;

const blockText = (block: IConflictBlock, choice: BlockChoice) => {
  if (choice === "both") return [...block.yours, ...block.theirs];
  if (choice) return block[choice];
  return [MARKERS.yours, ...block.yours, MARKERS.base, ...block.base, MARKERS.split, ...block.theirs, MARKERS.theirs];
};

/** The file with each block resolved by its own choice (block index → choice); blocks without one keep their markers. */
export const resolveEach = (parts: MergePart[], choices: Readonly<Record<number, BlockChoice>>) => {
  let index = -1;
  return parts
    .flatMap((part) => {
      if (part.kind === "text") return part.lines;
      index += 1;
      return blockText(part, choices[index] ?? null);
    })
    .join("\n");
};
