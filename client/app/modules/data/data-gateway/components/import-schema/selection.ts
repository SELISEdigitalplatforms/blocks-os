import type { ISchemaImportPreviewRow } from "@/modules/data/data-gateway/models/schema-import-export-notification";

/** Ticked schema names. */
export type Selection = ReadonlySet<string>;

export const isSelectable = (row: ISchemaImportPreviewRow) => row.status !== "blocked";

/** Every non-blocked row is ticked when the review opens (H4): the import used to take the whole file. */
export const defaultSelection = (rows: ISchemaImportPreviewRow[]): Selection =>
  new Set(rows.filter(isSelectable).map((row) => row.schemaName));

const selectableByName = (rows: ISchemaImportPreviewRow[]) =>
  new Map(rows.filter(isSelectable).map((row) => [row.schemaName, row]));

/** `start` and every selectable row it requires, transitively. */
const requiredClosure = (rows: ISchemaImportPreviewRow[], start: string[]): Set<string> => {
  const byName = selectableByName(rows);
  const seen = new Set<string>();
  const queue = [...start];
  for (let name = queue.pop(); name !== undefined; name = queue.pop()) {
    const row = byName.get(name);
    if (seen.has(name) || !row) continue;
    seen.add(name);
    queue.push(...row.requires);
  }
  return seen;
};

/** `start` and every ticked row that requires it, transitively. */
const dependentClosure = (
  rows: ISchemaImportPreviewRow[],
  selection: Selection,
  start: string,
): Set<string> => {
  const seen = new Set<string>([start]);
  let grew = true;
  while (grew) {
    grew = false;
    for (const row of rows) {
      if (
        !seen.has(row.schemaName) &&
        selection.has(row.schemaName) &&
        row.requires.some((name) => seen.has(name))
      ) {
        seen.add(row.schemaName);
        grew = true;
      }
    }
  }
  return seen;
};

export interface SelectionChange {
  selection: Selection;
  /** The other rows the change ticked (or unticked), in file order, for the status announcement. */
  alsoChanged: string[];
}

const inFileOrder = (rows: ISchemaImportPreviewRow[], names: Set<string>) =>
  rows.map((row) => row.schemaName).filter((name) => names.has(name));

/**
 * Ticks or unticks one row and keeps the selection consistent (D18): ticking a row ticks every row it
 * requires, unticking a row unticks every ticked row that requires it. Blocked rows never change.
 */
export const toggleRow = (
  rows: ISchemaImportPreviewRow[],
  selection: Selection,
  name: string,
  checked: boolean,
): SelectionChange => {
  if (!selectableByName(rows).has(name)) return { selection, alsoChanged: [] };
  const next = new Set(selection);
  const affected = checked
    ? requiredClosure(rows, [name])
    : dependentClosure(rows, selection, name);
  const changed = new Set<string>();
  for (const other of affected) {
    if (checked ? !next.has(other) : next.has(other)) {
      if (other !== name) changed.add(other);
      if (checked) next.add(other);
      else next.delete(other);
    }
  }
  return { selection: next, alsoChanged: inFileOrder(rows, changed) };
};

/**
 * The selection after the review was run again (a 409 or a refused selection): ticks are kept for rows
 * still selectable, rows new to the review start ticked, and every ticked row's requirements are ticked.
 */
export const carrySelection = (
  previousRows: ISchemaImportPreviewRow[],
  previous: Selection,
  rows: ISchemaImportPreviewRow[],
): Selection => {
  const known = new Set(previousRows.map((row) => row.schemaName));
  const kept = rows
    .filter(isSelectable)
    .filter((row) => (known.has(row.schemaName) ? previous.has(row.schemaName) : true))
    .map((row) => row.schemaName);
  return requiredClosure(rows, kept);
};
