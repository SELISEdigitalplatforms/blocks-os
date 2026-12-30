import { tStatic } from "@seliseblocks/genesis-os";
import type { PreviewField, PreviewRow } from "@/components/import-review";
import { CRON_PRESETS } from "@/modules/logic/scheduler/components/schedule-form-dialog/utils";
import {
  EDITABLE_FIELDS,
  fieldText,
  type FieldDrafts,
} from "@/modules/logic/scheduler/utils/schedule-transfer";

/*
 * The schedule import review shows a schedule as a short file, one line per setting, and diffs it like code:
 * "here now" (the matched schedule, or nothing for a new one) against "after import" (the file's schedule with the
 * user's edits). Edits go into the row's Keep + Check drafts, so what the diff shows is what the import sends.
 */

const LOGIC_SCHEDULER_MODULE = "logic.scheduler";

export type DiffKind = "same" | "changed" | "added" | "removed";

export type DiffLine = {
  /** Unique per line, e.g. "cronExpression" or "webhook.headers.X-Trace". */
  key: string;
  /** The setting's name as shown, e.g. "runs" or "header X-Trace". */
  label: string;
  /** The text here now; null when the line is not there. */
  before: string | null;
  /** The text after the import; null when the line is not there. */
  after: string | null;
  /** A plain-language note after the value, e.g. the cron preset's name. */
  afterNote?: string;
  kind: DiffKind;
  /** The Keep + Check field an edit of this line changes; absent when the line cannot be edited. */
  field?: string;
  /** For a header line: the header's name inside `webhook.headers`. */
  header?: string;
  /** The user changed this line. */
  edited: boolean;
};

type Item = Record<string, unknown> | null | undefined;

const lineText = (key: string) => tStatic(LOGIC_SCHEDULER_MODULE, key);

const LINES: { path: string; label: string }[] = [
  { path: "name", label: "SCHEDULE_TRANSFER.DIFF_NAME" },
  { path: "description", label: "SCHEDULE_TRANSFER.DIFF_DESCRIPTION" },
  { path: "cronExpression", label: "SCHEDULE_TRANSFER.DIFF_RUNS" },
  { path: "timeZone", label: "SCHEDULE_TRANSFER.DIFF_TIME_ZONE" },
  { path: "startDate", label: "SCHEDULE_TRANSFER.DIFF_STARTS" },
  { path: "endDate", label: "SCHEDULE_TRANSFER.DIFF_ENDS" },
  { path: "organizationId", label: "SCHEDULE_TRANSFER.DIFF_ORGANIZATION" },
  { path: "webhook.method", label: "SCHEDULE_TRANSFER.DIFF_METHOD" },
  { path: "webhook.url", label: "SCHEDULE_TRANSFER.DIFF_URL" },
  { path: "webhook.headers", label: "SCHEDULE_TRANSFER.DIFF_HEADER" },
  { path: "payload", label: "SCHEDULE_TRANSFER.DIFF_PAYLOAD" },
  { path: "tags", label: "SCHEDULE_TRANSFER.DIFF_TAGS" },
  { path: "language", label: "SCHEDULE_TRANSFER.DIFF_LANGUAGE" },
];

const read = (item: Item, path: string): unknown =>
  path
    .split(".")
    .reduce<unknown>(
      (value, part) =>
        value && typeof value === "object" ? (value as Record<string, unknown>)[part] : undefined,
      item,
    );

/** The shown text of a value; null for no value (missing, empty text, empty list or object). */
const shown = (value: unknown): string | null => {
  if (value === null || value === undefined || value === "") return null;
  if (Array.isArray(value)) return value.length ? value.join(", ") : null;
  if (typeof value === "object") return Object.keys(value).length ? JSON.stringify(value) : null;
  return String(value);
};

const kindOf = (before: string | null, after: string | null): DiffKind => {
  if (before === null) return "added";
  if (after === null) return "removed";
  return before === after ? "same" : "changed";
};

const headersOf = (value: unknown): Record<string, string> =>
  value && typeof value === "object" && !Array.isArray(value)
    ? (value as Record<string, string>)
    : {};

/** The headers the import will send: the edited JSON when it parses, else the file's. */
const draftHeaders = (draft: string | undefined, fallback: Record<string, string>) => {
  if (draft === undefined) return fallback;
  try {
    return headersOf(JSON.parse(draft || "{}"));
  } catch {
    return fallback;
  }
};

const cronNote = (value: string | null) =>
  value ? CRON_PRESETS.find((preset) => preset.value === value.trim())?.label : undefined;

/** The organization's name when the field offers it, else its id. */
const optionLabel = (field: PreviewField | undefined, value: string | null) => {
  if (!value || !field?.options) return value;
  const option = field.options.find((item) => String(item.value) === value);
  return option?.label ?? value;
};

/** The organization field, when the file's organization does not exist here and no other one was chosen. */
export const organizationNotFound = (row: PreviewRow, drafts: FieldDrafts | undefined) => {
  const field = row.fields.find((item) => item.field === "organizationId");
  return field?.warning && drafts?.organizationId === undefined ? field : undefined;
};

/**
 * The lines of one schedule. `current` is the schedule here (matched rows), `incoming` the file's schedule as the
 * import would save it. Lines with no value on either side are left out.
 */
export const scheduleDiffLines = (
  row: PreviewRow,
  current: Item,
  incoming: Item,
  drafts: FieldDrafts | undefined,
): DiffLine[] => {
  const fields = new Map(row.fields.map((field) => [field.field, field]));
  const editable = (path: string) => EDITABLE_FIELDS.has(path) && fields.has(path);
  const lines: DiffLine[] = [];

  for (const { path, label } of LINES) {
    if (path === "webhook.headers") {
      const before = headersOf(read(current, path));
      const file = headersOf(read(incoming, path));
      const after = draftHeaders(drafts?.[path], file);
      const names = [...new Set([...Object.keys(before), ...Object.keys(after)])];
      for (const name of names) {
        const b = current ? shown(before[name]) : null;
        const a = name in after ? (after[name] ?? "") : null;
        if (b === null && a === null) continue;
        lines.push({
          key: `${path}.${name}`,
          label: `${lineText(label)} ${name}`,
          before: b,
          after: a,
          kind: kindOf(b, a),
          field: editable(path) ? path : undefined,
          header: name,
          edited: drafts?.[path] !== undefined && after[name] !== file[name],
        });
      }
      continue;
    }

    const field = fields.get(path);
    const draft = drafts?.[path];
    const isOrganization = path === "organizationId";
    const rawBefore = current ? shown(read(current, path)) : null;
    const fileAfter = shown(read(incoming, path)) ?? (field ? shown(field.fileValue) : null);
    const rawAfter = draft === undefined ? fileAfter : draft;
    const before = isOrganization ? optionLabel(field, rawBefore) : rawBefore;
    const after = isOrganization ? optionLabel(field, rawAfter) : rawAfter;
    if (before === null && after === null) continue;
    lines.push({
      key: path,
      label: lineText(label),
      before,
      after,
      afterNote: path === "cronExpression" ? cronNote(after) : undefined,
      kind: kindOf(before, after),
      field: editable(path) ? path : undefined,
      edited: draft !== undefined && !!field && draft !== fieldText(field),
    });
  }
  return lines;
};

/** The editor text a line starts from: the user's draft, else the value the import would send. */
export const editorText = (
  line: DiffLine,
  row: PreviewRow,
  incoming: Item,
  drafts: FieldDrafts | undefined,
) => {
  if (!line.field) return "";
  if (line.header)
    return (
      draftHeaders(drafts?.[line.field], headersOf(read(incoming, line.field)))[line.header] ?? ""
    );
  if (drafts?.[line.field] !== undefined) return drafts[line.field];
  const field = row.fields.find((item) => item.field === line.field);
  return field ? fieldText(field) : (shown(read(incoming, line.field)) ?? "");
};

/** The draft after editing one line; a header edit rewrites the whole headers JSON. */
export const withLineEdit = (
  line: DiffLine,
  value: string,
  incoming: Item,
  drafts: FieldDrafts | undefined,
): [field: string, draft: string] => {
  const field = line.field!;
  if (!line.header) return [field, value];
  const headers = {
    ...draftHeaders(drafts?.[field], headersOf(read(incoming, field))),
    [line.header]: value,
  };
  return [field, JSON.stringify(headers, null, 2)];
};

/** The draft after "Use file value" on one line, or undefined to drop the field's draft. */
export const withLineReset = (
  line: DiffLine,
  incoming: Item,
  drafts: FieldDrafts | undefined,
): string | undefined => {
  if (!line.header || !line.field) return undefined;
  const file = headersOf(read(incoming, line.field));
  const headers: Record<string, string> = { ...draftHeaders(drafts?.[line.field], file) };
  if (line.header in file) headers[line.header] = file[line.header];
  else delete headers[line.header];
  const same = JSON.stringify(headers) === JSON.stringify(file);
  return same ? undefined : JSON.stringify(headers, null, 2);
};
