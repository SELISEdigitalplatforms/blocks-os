import { shownValue, type FieldChange, type JsonValue } from "@/components/import-review";

/** How a step or connection differs after the import. */
export type ChangeMark = "added" | "changed" | "removed";

/** One line of the change list. */
export type ChangeLine = {
  key: string;
  mark: ChangeMark;
  /** The step's name, "Workflow" for a top-level field, or "A → B" for a connection. */
  subject: string;
  /** What changed: a field name, or empty for a whole step or connection. */
  field: string;
  /** Shown text of the value here now (null when there was none). */
  before: string | null;
  /** Shown text of the value after the import (null when there is none). */
  after: string | null;
};

type Item = Record<string, JsonValue> | null | undefined;

const STEP = /^nodes\[([^\]]+)\](?:\.(.+))?$/;
const CONNECTION = /^edges\[(.+)\]$/;
const PARAMETER = /^parameters\.(.+)$/;

const stepNames = (...items: Item[]) => {
  const names: Record<string, string> = {};
  for (const item of items) {
    for (const node of (item?.nodes as Record<string, unknown>[] | undefined) ?? []) {
      const id = String(node.id ?? "");
      if (id && !names[id]) names[id] = String(node.name ?? id);
    }
  }
  return names;
};

const markOf = (change: FieldChange): ChangeMark => {
  const before = change.mine === null || change.mine === undefined;
  const after = change.incoming === null || change.incoming === undefined;
  if (before && !after) return "added";
  if (!before && after) return "removed";
  return "changed";
};

/**
 * The server's change list (paths in the export file's notation) as readable lines and as marks for the two canvases.
 * Step paths name the step; connection keys ("a->h->b->h") name both steps.
 */
export const readChanges = (changes: FieldChange[] | undefined, current: Item, incoming: Item) => {
  const names = stepNames(incoming, current);
  const lines: ChangeLine[] = [];
  const nodeMarks: Record<string, ChangeMark> = {};
  const edgeMarks: Record<string, ChangeMark> = {};

  for (const change of changes ?? []) {
    const mark = markOf(change);
    const step = STEP.exec(change.field);
    const connection = CONNECTION.exec(change.field);
    if (step) {
      const [, id, rest] = step;
      // A whole step added or removed wins over a field change of the same step.
      if (!rest || !nodeMarks[id]) nodeMarks[id] = rest ? "changed" : mark;
      lines.push({
        key: change.field,
        mark: rest ? "changed" : mark,
        subject: names[id] ?? id,
        field: rest ? (PARAMETER.exec(rest)?.[1] ?? rest) : "",
        before: rest ? shownValue(change.mine) : null,
        after: rest ? shownValue(change.incoming) : null,
      });
    } else if (connection) {
      const [source, , target] = connection[1].split("->");
      edgeMarks[connection[1]] = mark;
      lines.push({
        key: change.field,
        mark,
        subject: `${names[source] ?? source} → ${names[target] ?? target}`,
        field: "",
        before: null,
        after: null,
      });
    } else {
      lines.push({
        key: change.field,
        mark: "changed",
        subject: "",
        field: change.field,
        before: shownValue(change.mine),
        after: shownValue(change.incoming),
      });
    }
  }

  return { lines, nodeMarks, edgeMarks };
};

/** Marks for the "Here now" canvas: only what the import removes. */
export const removedOnly = (marks: Record<string, ChangeMark>) =>
  Object.fromEntries(Object.entries(marks).filter(([, mark]) => mark === "removed"));

/** Marks for the "After import" canvas: what the import adds or changes. */
export const withoutRemoved = (marks: Record<string, ChangeMark>) =>
  Object.fromEntries(Object.entries(marks).filter(([, mark]) => mark !== "removed"));
