import { Fragment, useState } from "react";
import { ChevronsUpDown, Clock, Pencil } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Button } from "@/components/ui-kits/button/button";
import { Input } from "@/components/ui-kits/input/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import type { JsonValue, PreviewField, PreviewRow } from "@/components/import-review";
import { cn } from "@/lib/utils";
import { TimezoneSelect } from "@/modules/logic/scheduler/components/timezone-select";
import {
  editorText,
  scheduleDiffLines,
  withLineEdit,
  withLineReset,
  type DiffLine,
} from "@/modules/logic/scheduler/utils/schedule-diff";
import { fieldText, type FieldDrafts } from "@/modules/logic/scheduler/utils/schedule-transfer";

const LOGIC_SCHEDULER_MODULE = "logic.scheduler";

export type DiffView = "split" | "unified";

type Item = Record<string, unknown> | null | undefined;

const display = (value: JsonValue): string | null => {
  if (value === null || value === undefined) return null;
  return typeof value === "string" ? value : JSON.stringify(value);
};

const HELP: Record<string, string> = {
  cronExpression: "SCHEDULE_TRANSFER.DIFF_HELP_RUNS",
  "webhook.url": "SCHEDULE_TRANSFER.DIFF_HELP_URL",
  payload: "SCHEDULE_TRANSFER.DIFF_HELP_PAYLOAD",
  organizationId: "SCHEDULE_TRANSFER.DIFF_HELP_ORGANIZATION",
};

type EditorProps = Readonly<{
  line: DiffLine;
  field: PreviewField | undefined;
  value: string;
  error?: string;
  onChange: (value: string) => void;
}>;

/** The control of one edited line: the organization and time-zone pickers, a JSON box or a text field. */
const LineControl = ({ line, field, value, onChange }: Omit<EditorProps, "error">) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const options = (!line.header && field?.options) || [];
  if (options.length && field) {
    const fileValue = fieldText(field);
    const keepFileValue = !!fileValue && !options.some((o) => String(o.value) === fileValue);
    return (
      <Select value={value} onValueChange={onChange}>
        <SelectTrigger aria-label={line.label} className="h-8 max-w-[520px] font-mono text-xs">
          <SelectValue />
        </SelectTrigger>
        <SelectContent>
          {keepFileValue ? (
            <SelectItem value={fileValue}>
              {t("SCHEDULE_TRANSFER.KEEP_FILE_VALUE", { value: fileValue })}
            </SelectItem>
          ) : null}
          {options.map((option, index) => (
            <SelectItem key={`${line.key}-${index}`} value={String(option.value)}>
              {option.label ?? display(option.value)}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
    );
  }
  if (line.field === "timeZone") {
    return (
      <div className="max-w-[520px]">
        <TimezoneSelect value={value} onChange={onChange} />
      </div>
    );
  }
  if (line.field === "payload") {
    return (
      <Textarea
        aria-label={line.label}
        className="max-w-[520px] font-mono text-xs"
        rows={4}
        value={value}
        onChange={(event) => onChange(event.target.value)}
      />
    );
  }
  return (
    <Input
      aria-label={line.label}
      className="h-8 max-w-[520px] font-mono text-xs"
      value={value}
      onChange={(event) => onChange(event.target.value)}
    />
  );
};

/** The strip under an edited line, lined up with the "after import" text. */
const LineEditor = ({
  line,
  field,
  value,
  error,
  onChange,
  onReset,
  onDone,
}: EditorProps & Readonly<{ onReset: () => void; onDone: () => void }>) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const help = line.field ? HELP[line.field] : undefined;
  return (
    <div
      className="flex flex-col gap-1.5 border-y border-l-2 border-y-primary/20 border-l-primary bg-primary/5 px-3 py-2 font-sans"
      data-testid="schedule-diff-editor"
    >
      <p className="text-xs text-medium-emphasis">
        <span className="font-semibold text-high-emphasis">{line.label}</span>
        {help ? ` · ${t(help)}` : null}
      </p>
      <LineControl line={line} field={field} value={value} onChange={onChange} />
      {error ? <p className="text-xs text-error">{error}</p> : null}
      <div className="flex gap-2">
        <Button type="button" size="xs" variant="outline" onClick={onReset}>
          {t("SCHEDULE_TRANSFER.USE_FILE_VALUE")}
        </Button>
        <Button type="button" size="xs" onClick={onDone}>
          {t("SCHEDULE_TRANSFER.DONE")}
        </Button>
      </div>
    </div>
  );
};

type Block = { line: DiffLine; index: number } | { fold: number };

/** Lines to show: every change with one line around it; longer unchanged runs fold into one bar. */
const blocksOf = (lines: DiffLine[], expanded: boolean): Block[] => {
  const changed = lines.map((line) => line.kind !== "same");
  const any = changed.some(Boolean);
  const visible = lines.map(
    (_, i) => expanded || !any || changed[i] || !!changed[i - 1] || !!changed[i + 1],
  );
  const blocks: Block[] = [];
  let i = 0;
  while (i < lines.length) {
    if (visible[i]) {
      blocks.push({ line: lines[i], index: i });
      i++;
      continue;
    }
    let j = i;
    while (j < lines.length && !visible[j]) j++;
    if (j - i < 2) for (let k = i; k < j; k++) blocks.push({ line: lines[k], index: k });
    else blocks.push({ fold: j - i });
    i = j;
  }
  return blocks;
};

const ADDED = "bg-success/10";
const REMOVED = "bg-error/10";
const EMPTY = "bg-muted/50";

const Value = ({
  line,
  side,
  note,
}: Readonly<{ line: DiffLine; side: "before" | "after"; note?: string }>) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const text = line[side];
  const strong =
    line.kind === "changed"
      ? side === "before"
        ? "rounded-sm bg-error/25"
        : "rounded-sm bg-success/25"
      : "";
  return (
    <>
      <span className="text-medium-emphasis">{line.label}: </span>
      <span className={cn("px-0.5", strong)}>{text}</span>
      {side === "after" && line.edited ? (
        <span className="ms-1.5 rounded-sm bg-primary/10 px-1 font-sans text-[10px] font-semibold text-primary">
          {t("SCHEDULE_TRANSFER.EDITED")}
        </span>
      ) : null}
      {note ? <span className="text-medium-emphasis">{`  # ${note}`}</span> : null}
    </>
  );
};

type Props = Readonly<{
  row: PreviewRow;
  current: Item;
  incoming: Item;
  drafts: FieldDrafts;
  errors: FieldDrafts;
  view: DiffView;
  editable: boolean;
  /** The line whose editor is open, by key. */
  editing: string | null;
  onEditingChange: (key: string | null) => void;
  /** Set a field's draft; undefined drops it, so the file value is sent. */
  onFieldChange: (field: string, value: string | undefined) => void;
}>;

/** The schedule as a short file, diffed like code: "here now" against "after import", split or unified. */
export const ScheduleFileDiff = ({
  row,
  current,
  incoming,
  drafts,
  errors,
  view,
  editable,
  editing,
  onEditingChange,
  onFieldChange,
}: Props) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const [expanded, setExpanded] = useState(false);
  const lines = scheduleDiffLines(row, current, incoming, drafts);
  const fields = new Map(row.fields.map((field) => [field.field, field]));
  const orgWarning = fields.get("organizationId")?.warning;
  const noteOf = (line: DiffLine) => {
    if (line.key === "organizationId" && orgWarning && drafts.organizationId === undefined) {
      return t("SCHEDULE_TRANSFER.DIFF_ORG_NOT_HERE");
    }
    return line.afterNote;
  };
  let left = 0;
  let right = 0;
  const numbers = lines.map((line) => ({
    before: line.before === null ? null : ++left,
    after: line.after === null ? null : ++right,
  }));
  const blocks = blocksOf(lines, expanded);
  const changed = lines.filter((line) => line.kind !== "same").length;
  const stat = !current
    ? t("SCHEDULE_TRANSFER.DIFF_STAT_NEW", { count: lines.length })
    : changed
      ? t("SCHEDULE_TRANSFER.DIFF_STAT", { changed, same: lines.length - changed })
      : t("SCHEDULE_TRANSFER.DIFF_STAT_SAME");

  const canEdit = (line: DiffLine) => editable && !!line.field && line.after !== null;
  const editButton = (line: DiffLine) =>
    canEdit(line) ? (
      <button
        type="button"
        aria-label={t("SCHEDULE_TRANSFER.EDIT_LINE", { name: line.label })}
        aria-pressed={editing === line.key}
        onClick={() => onEditingChange(editing === line.key ? null : line.key)}
        className={cn(
          "my-px inline-flex h-5 shrink-0 items-center gap-1 rounded-sm border px-1.5 font-sans text-[11px] font-medium",
          editing === line.key
            ? "border-primary bg-primary text-primary-foreground"
            : "border-transparent text-medium-emphasis hover:border-primary/40 hover:bg-background hover:text-primary",
        )}
      >
        <Pencil aria-hidden="true" className="h-3 w-3" />
        {t("SCHEDULE_TRANSFER.EDIT")}
      </button>
    ) : null;

  const editor = (line: DiffLine) => {
    const field = fields.get(line.field ?? "");
    return (
      <LineEditor
        line={line}
        field={field}
        value={editorText(line, row, incoming, drafts)}
        error={line.field ? errors[line.field] : undefined}
        onChange={(value) => onFieldChange(...withLineEdit(line, value, incoming, drafts))}
        onReset={() => {
          if (line.field) onFieldChange(line.field, withLineReset(line, incoming, drafts));
          onEditingChange(null);
        }}
        onDone={() => onEditingChange(null)}
      />
    );
  };

  const fold = (count: number, key: string) => (
    <button
      key={key}
      type="button"
      onClick={() => setExpanded(true)}
      className="flex h-7 w-full items-center gap-2 border-y bg-primary/5 px-3 text-left font-sans text-xs text-medium-emphasis hover:bg-primary/10"
    >
      <ChevronsUpDown aria-hidden="true" className="h-3 w-3" />
      {t("SCHEDULE_TRANSFER.SHOW_UNCHANGED", { count })}
    </button>
  );

  // A new schedule or one with nothing to change reads as one plain file.
  const single = !current || changed === 0;
  const num = "select-none pe-2 text-right text-medium-emphasis";
  const sign = "select-none text-center";

  return (
    <div
      className="overflow-hidden rounded-lg border bg-card text-card-foreground"
      data-testid="schedule-file-diff"
    >
      <div className="flex h-10 items-center gap-2.5 border-b bg-muted/50 px-3 text-xs">
        <Clock aria-hidden="true" className="h-3.5 w-3.5 text-medium-emphasis" />
        <span className="font-semibold">{row.name}</span>
        <span className={current && !changed ? "text-medium-emphasis" : "text-success"}>
          {stat}
        </span>
        <span className="ms-auto text-medium-emphasis">
          {!current
            ? t("SCHEDULE_TRANSFER.IN_THE_FILE")
            : changed
              ? `${t("SCHEDULE_TRANSFER.HERE_NOW")} → ${t("SCHEDULE_TRANSFER.AFTER_IMPORT")}`
              : t("SCHEDULE_TRANSFER.HERE_NOW")}
        </span>
      </div>
      <div className="font-mono text-xs leading-[22px]">
        {blocks.map((block, b) => {
          if ("fold" in block) return fold(block.fold, `fold-${b}`);
          const { line, index } = block;
          const n = numbers[index];
          const removed = line.kind === "changed" || line.kind === "removed";
          const added = line.kind === "changed" || line.kind === "added";
          const open = editing === line.key && canEdit(line);
          if (view === "split" && !single) {
            const lBg = line.before === null ? EMPTY : removed ? REMOVED : "";
            const rBg = line.after === null ? EMPTY : added ? ADDED : "";
            return (
              <Fragment key={line.key}>
                <div
                  className="grid grid-cols-[44px_18px_minmax(0,1fr)_44px_18px_minmax(0,1fr)]"
                  data-testid="schedule-diff-line"
                  data-kind={line.kind}
                >
                  <span className={cn(num, lBg)}>{n.before}</span>
                  <span className={cn(sign, "text-error", lBg)}>
                    {line.before !== null && removed ? "−" : ""}
                  </span>
                  <span className={cn("whitespace-pre-wrap break-all pe-3", lBg)}>
                    {line.before === null ? null : <Value line={line} side="before" />}
                  </span>
                  <span className={cn(num, "border-l", rBg)}>{n.after}</span>
                  <span className={cn(sign, "text-success", rBg)}>
                    {line.after !== null && added ? "+" : ""}
                  </span>
                  <span className={cn("flex items-start gap-2 pe-3", rBg)}>
                    {line.after === null ? null : (
                      <>
                        <span className="min-w-0 whitespace-pre-wrap break-all">
                          <Value line={line} side="after" note={noteOf(line)} />
                        </span>
                        {editButton(line)}
                      </>
                    )}
                  </span>
                </div>
                {open ? (
                  <div className="grid grid-cols-[44px_18px_minmax(0,1fr)_44px_18px_minmax(0,1fr)]">
                    <span className="col-start-4 col-end-7 border-l">{editor(line)}</span>
                  </div>
                ) : null}
              </Fragment>
            );
          }
          const row4 = "grid grid-cols-[44px_44px_18px_minmax(0,1fr)]";
          const row3 = "grid grid-cols-[44px_18px_minmax(0,1fr)]";
          const same = line.kind === "same";
          return (
            <Fragment key={line.key}>
              {!same && line.before !== null ? (
                <div
                  className={cn(row4, REMOVED)}
                  data-testid="schedule-diff-line"
                  data-kind={line.kind}
                >
                  <span className={num}>{n.before}</span>
                  <span className={num} />
                  <span className={cn(sign, "text-error")}>−</span>
                  <span className="whitespace-pre-wrap break-all pe-3">
                    <Value line={line} side="before" />
                  </span>
                </div>
              ) : null}
              {line.after !== null ? (
                <div
                  className={cn(single ? row3 : row4, same ? "" : ADDED)}
                  data-testid={same || line.before === null ? "schedule-diff-line" : undefined}
                  data-kind={line.kind}
                >
                  {single ? null : <span className={num}>{same ? n.before : null}</span>}
                  <span className={num}>{n.after}</span>
                  <span className={cn(sign, "text-success")}>{same ? "" : "+"}</span>
                  <span className="flex items-start gap-2 pe-3">
                    <span className="min-w-0 whitespace-pre-wrap break-all">
                      <Value line={line} side="after" note={noteOf(line)} />
                    </span>
                    {editButton(line)}
                  </span>
                </div>
              ) : null}
              {open ? <div className="w-full">{editor(line)}</div> : null}
            </Fragment>
          );
        })}
      </div>
    </div>
  );
};
