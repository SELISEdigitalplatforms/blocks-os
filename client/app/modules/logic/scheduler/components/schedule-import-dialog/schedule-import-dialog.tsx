import { useRef, useState, type ReactNode } from "react";
import { AlertTriangle, FileJson, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Alert, AlertDescription } from "@/modules/logic/components/ui-kits/alert/alert";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Input } from "@/components/ui-kits/input/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Textarea } from "@/components/ui-kits/textarea/textarea";
import {
  ImportActionSelect,
  ImportDropZone,
  ImportFileCard,
  ImportReviewList,
  defaultImportAction,
  shownValue,
  type FieldChange,
  type ImportAction,
  ImportSecretChecklist,
  ImportStatusChip,
  ImportSteps,
  ImportValuePair,
  type ImportPreview,
  type ImportRowChoice,
  type JsonValue,
  type PreviewField,
  type PreviewRow,
  type PreviewWarning,
  type UnwrappedEnvelope,
} from "@/components/import-review";
import { formatDate } from "@/lib/utils";
import { TimezoneSelect } from "@/modules/logic/scheduler/components/timezone-select";
import { useScheduleImport } from "@/modules/logic/scheduler/hooks/use-schedule-transfer";
import {
  EDITABLE_FIELDS,
  changedFields,
  fieldText,
  rowErrors,
  scheduleBlockedText,
  scheduleTransferErrorText,
  scheduleWarningText,
  type FieldDrafts,
} from "@/modules/logic/scheduler/utils/schedule-transfer";
import type { ScheduleTransferItem } from "@/modules/logic/scheduler/types/schedule.service.type";

const LOGIC_SCHEDULER_MODULE = "logic.scheduler";

type Envelope = UnwrappedEnvelope<ScheduleTransferItem>;

const display = (value: JsonValue): string | null => {
  if (value === null || value === undefined) return null;
  return typeof value === "string" ? value : JSON.stringify(value);
};

const ErrorAlert = ({ children }: Readonly<{ children: ReactNode }>) => (
  <Alert variant="destructive" role="alert">
    <AlertTriangle className="h-4 w-4" />
    <AlertDescription className="text-xs">{children}</AlertDescription>
  </Alert>
);

const WarningLine = ({ warning }: Readonly<{ warning: PreviewWarning }>) => (
  <li className="flex items-start gap-1.5 text-xs">
    <AlertTriangle aria-hidden="true" className="mt-0.5 h-3.5 w-3.5 shrink-0 text-warning-700" />
    <span>{scheduleWarningText(warning)}</span>
  </li>
);

type FieldProps = Readonly<{
  field: PreviewField;
  value: string;
  error?: string;
  disabled: boolean;
  onChange: (value: string) => void;
}>;

/** The editor of one Keep + Check field, prefilled with the file value. */
const FieldEditor = ({ field, value, disabled, onChange }: Omit<FieldProps, "error">) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const options = field.options ?? [];
  if (options.length) {
    const fileValue = fieldText(field);
    const keepFileValue = !!fileValue && !options.some((o) => String(o.value) === fileValue);
    return (
      <Select disabled={disabled} value={value} onValueChange={onChange}>
        <SelectTrigger aria-label={field.field} className="h-9 text-xs">
          <SelectValue />
        </SelectTrigger>
        <SelectContent>
          {keepFileValue ? (
            <SelectItem value={fileValue}>
              {t("SCHEDULE_TRANSFER.KEEP_FILE_VALUE", { value: fileValue })}
            </SelectItem>
          ) : null}
          {options.map((option, index) => (
            <SelectItem key={`${field.field}-${index}`} value={String(option.value)}>
              {option.label ?? display(option.value)}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
    );
  }
  if (field.field === "timeZone") {
    return <TimezoneSelect value={value} disabled={disabled} onChange={onChange} />;
  }
  if (field.field === "payload" || field.field === "webhook.headers") {
    return (
      <Textarea
        aria-label={field.field}
        className="font-mono text-xs"
        rows={4}
        value={value}
        disabled={disabled}
        onChange={(event) => onChange(event.target.value)}
      />
    );
  }
  return (
    <Input
      aria-label={field.field}
      className="h-9 font-mono text-xs"
      value={value}
      disabled={disabled}
      onChange={(event) => onChange(event.target.value)}
    />
  );
};

/** One Keep + Check field: its editor (or, for a field that cannot change, file vs target), warning and error. */
const FieldCheck = ({ field, value, error, disabled, onChange }: FieldProps) => (
  <div className="flex flex-col gap-1.5 rounded-md border p-3">
    <p className="break-all font-mono text-xs font-semibold">{field.field}</p>
    {EDITABLE_FIELDS.has(field.field) ? (
      <FieldEditor field={field} value={value} disabled={disabled} onChange={onChange} />
    ) : null}
    {display(field.targetValue) !== null || !EDITABLE_FIELDS.has(field.field) ? (
      <ImportValuePair mine={display(field.targetValue)} incoming={display(field.fileValue)} />
    ) : null}
    {field.warning ? (
      <ul>
        <WarningLine warning={field.warning} />
      </ul>
    ) : null}
    {error ? <p className="text-xs text-destructive">{error}</p> : null}
  </div>
);

/** The Keep fields (spec 6.5): shown from the item, never editable. */
const KEEP_FIELDS = ["description", "webhook.method", "tags", "language"] as const;

const keepValue = (item: ScheduleTransferItem | undefined, path: string): string | null => {
  const value =
    path === "webhook.method"
      ? (item?.webhook as Record<string, unknown> | null | undefined)?.method
      : item?.[path];
  if (Array.isArray(value)) return value.length ? value.join(", ") : null;
  return value === "" ? null : display(value);
};

type DetailProps = Readonly<{
  row: PreviewRow;
  item: ScheduleTransferItem | undefined;
  envelope: Envelope;
  action: ImportAction;
  drafts: FieldDrafts;
  errors: FieldDrafts;
  disabled: boolean;
  onActionChange: (action: ImportAction) => void;
  onFieldChange: (field: string, value: string) => void;
}>;

/** "Field · Here now · After import", one line per change the import makes to the matched schedule. */
const CompareTable = ({ changes }: Readonly<{ changes: FieldChange[] }>) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const empty = t("os.import-review:IMPORT_REVIEW_LIST.EMPTY");
  return (
    <table className="w-full table-fixed text-sm" data-testid="schedule-import-changes">
      <thead>
        <tr className="border-b text-left text-xs text-medium-emphasis">
          <th className="w-[30%] px-5 py-2 font-medium">
            {t("os.import-review:IMPORT_REVIEW_LIST.FIELD")}
          </th>
          <th className="px-3 py-2 font-medium">{t("SCHEDULE_TRANSFER.HERE_NOW")}</th>
          <th className="px-3 py-2 font-medium">{t("SCHEDULE_TRANSFER.AFTER_IMPORT")}</th>
        </tr>
      </thead>
      <tbody>
        {changes.map((change) => (
          <tr key={change.field} className="border-b align-top">
            <td className="break-words px-5 py-2.5 font-medium">{change.field}</td>
            <td className="break-words px-3 py-2.5 font-mono text-xs">
              <del className="rounded-sm bg-error/10 px-1.5 py-0.5 text-error">
                {shownValue(change.mine) ?? empty}
              </del>
            </td>
            <td className="break-words px-3 py-2.5 font-mono text-xs">
              <ins className="rounded-sm bg-success/10 px-1.5 py-0.5 text-success no-underline">
                {shownValue(change.incoming) ?? empty}
              </ins>
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
};

/** The selected schedule: its action, what an update changes, and the values to check for this project. */
const ImportDetail = ({
  row,
  item,
  envelope,
  action,
  drafts,
  errors,
  disabled,
  onActionChange,
  onFieldChange,
}: DetailProps) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const blocked = row.status === "blocked";
  const matched = row.status === "changed" || row.status === "same";
  const writes = action !== "skip";
  const name = row.name ?? "";
  const secrets = row.requires.filter((need) => need.kind === "secret").map((need) => need.name);
  const fieldWarningShown = (field: PreviewField) =>
    row.warnings.some(
      (warning) => warning.code === field.warning?.code && warning.field === field.warning?.field,
    );
  const changes = row.changes ?? [];
  const masked = envelope.maskedValues.filter((value) => value.itemKey === row.key).length;
  const notes = [
    masked ? t("SCHEDULE_TRANSFER.MASKED_NOTE", { count: masked }) : null,
    t("SCHEDULE_TRANSFER.SIGNING_SECRET_NOTE"),
    action === "update"
      ? t("SCHEDULE_TRANSFER.KEEPS_STATE_NOTE")
      : t("SCHEDULE_TRANSFER.INACTIVE_NOTE"),
  ].filter(Boolean);

  return (
    <div className="flex min-h-0 min-w-0 flex-1 flex-col" data-testid="schedule-import-row">
      <div className="flex h-14 shrink-0 flex-wrap items-center gap-2.5 border-b px-5">
        <h3 className="truncate text-base font-semibold">{name}</h3>
        <ImportStatusChip status={row.status} />
        {matched ? (
          <ImportActionSelect
            name={name}
            value={action}
            disabled={disabled}
            onChange={onActionChange}
          />
        ) : null}
      </div>
      <div className="min-h-0 flex-1 overflow-y-auto">
        {blocked ? (
          <p className="px-5 py-4 text-sm">{scheduleBlockedText(row.reasonCode)}</p>
        ) : null}
        {matched ? (
          <>
            <p className="flex items-center gap-2 px-5 pb-2 pt-4 text-sm font-semibold">
              {t("os.import-review:IMPORT_REVIEW_LIST.CHANGES")}
              <span className="font-medium text-medium-emphasis">{changes.length}</span>
            </p>
            {changes.length ? (
              <CompareTable changes={changes} />
            ) : (
              <p className="px-5 pb-3 text-sm text-medium-emphasis">
                {t("os.import-review:IMPORT_REVIEW_LIST.SAME_HERE")}
              </p>
            )}
          </>
        ) : null}
        {!blocked && writes ? (
          <div className="flex flex-col gap-3 px-5 py-4">
            {row.fields.length ? (
              <p className="text-sm font-semibold">
                {t("os.import-review:IMPORT_REVIEW_LIST.VALUES_HERE")}
              </p>
            ) : null}
            {row.warnings.length ? (
              <ul className="flex flex-col gap-1">
                {row.warnings.map((warning, index) => (
                  <WarningLine
                    key={`${warning.code}-${warning.field ?? ""}-${index}`}
                    warning={warning}
                  />
                ))}
              </ul>
            ) : null}
            {secrets.length ? (
              <p className="break-words text-xs">
                {t("SCHEDULE_TRANSFER.NEEDS_SECRETS", { names: secrets.join(", ") })}
              </p>
            ) : null}
            {row.fields.map((field) => (
              <FieldCheck
                key={field.field}
                field={fieldWarningShown(field) ? { ...field, warning: null } : field}
                value={drafts[field.field] ?? fieldText(field)}
                error={errors[field.field]}
                disabled={disabled}
                onChange={(value) => onFieldChange(field.field, value)}
              />
            ))}
            {!matched
              ? KEEP_FIELDS.map((path) => {
                  const value = keepValue(item, path);
                  return value === null ? null : (
                    <p key={path} className="break-words text-xs text-medium-emphasis">
                      <span className="font-semibold">{path}</span> {value}
                    </p>
                  );
                })
              : null}
            <ul className="flex flex-col gap-0.5 text-xs text-medium-emphasis">
              {notes.map((note) => (
                <li key={note}>{note}</li>
              ))}
            </ul>
          </div>
        ) : null}
      </div>
    </div>
  );
};

/** Where the file came from and when it was exported, next to the title. */
const SourceLine = ({ envelope }: Readonly<{ envelope: Envelope }>) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const { source, exportedAt } = envelope;
  const parts = [
    source
      ? t("SCHEDULE_TRANSFER.SOURCE", {
          environment: source.environment,
          projectName: source.projectName,
        })
      : null,
    exportedAt
      ? t("SCHEDULE_TRANSFER.EXPORTED_AT", { date: formatDate(new Date(exportedAt)) })
      : null,
  ].filter(Boolean);
  if (!parts.length) return null;
  return <p className="truncate text-xs text-medium-emphasis">{parts.join(" · ")}</p>;
};

type Props = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
};

/**
 * Import schedules from an export file (story #258 S4, revision 2026-12-13): read the file, show the server's preview
 * as a list next to the selected schedule's changes and values, let the user choose create, update, copy or skip per
 * row, then queue the import. Nothing is saved before Import; created schedules start inactive, updated ones keep
 * their state, and an update of a schedule changed since the review fails that row.
 */
export const ScheduleImportDialog = ({ open, onOpenChange }: Props) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const inputRef = useRef<HTMLInputElement>(null);
  // Bumped on every pick and every reset: an answer for an older file is dropped.
  const ticket = useRef(0);
  const [picked, setPicked] = useState<{ name: string; size: number } | null>(null);
  const [envelope, setEnvelope] = useState<Envelope | null>(null);
  const [preview, setPreview] = useState<ImportPreview | null>(null);
  const [actions, setActions] = useState<Record<string, ImportAction>>({});
  const [selectedKey, setSelectedKey] = useState<string | null>(null);
  const [drafts, setDrafts] = useState<Record<string, FieldDrafts>>({});
  const [readError, setReadError] = useState<string | null>(null);
  const [previewError, setPreviewError] = useState<string | null>(null);
  const [applyError, setApplyError] = useState<string | null>(null);
  const { read, preview: previewMutation, apply } = useScheduleImport();

  const reset = () => {
    ticket.current += 1;
    setPicked(null);
    setEnvelope(null);
    setPreview(null);
    setActions({});
    setSelectedKey(null);
    setDrafts({});
    setReadError(null);
    setPreviewError(null);
    setApplyError(null);
  };

  const close = () => {
    reset();
    onOpenChange(false);
  };

  const runPreview = async (next: Envelope, mine = ticket.current) => {
    setPreviewError(null);
    try {
      const answer = await previewMutation.mutateAsync(next);
      if (mine !== ticket.current) return;
      setPreview(answer);
      setActions(Object.fromEntries(answer.rows.map((row) => [row.key, defaultImportAction(row)])));
      setSelectedKey(answer.rows[0]?.key ?? null);
    } catch (error) {
      if (mine === ticket.current) setPreviewError(scheduleTransferErrorText(error));
    }
  };

  const pick = async (files: File[]) => {
    reset();
    const mine = ticket.current;
    const chosen = files[0];
    if (!chosen) return;
    if (files.length > 1) {
      setReadError(t("SCHEDULE_TRANSFER.ONE_FILE"));
      return;
    }
    setPicked({ name: chosen.name, size: chosen.size });
    let next: Envelope;
    try {
      next = await read.mutateAsync(chosen);
    } catch (error) {
      if (mine !== ticket.current) return;
      setPicked(null);
      setReadError(scheduleTransferErrorText(error));
      return;
    }
    if (mine !== ticket.current) return;
    setEnvelope(next);
    await runPreview(next, mine);
  };

  const setDraft = (key: string, field: string, value: string) =>
    setDrafts((current) => ({ ...current, [key]: { ...current[key], [field]: value } }));

  const rows = preview?.rows ?? [];
  const actionOf = (row: PreviewRow): ImportAction =>
    row.status === "blocked" ? "skip" : (actions[row.key] ?? "skip");
  const written = rows.filter((row) => actionOf(row) !== "skip");
  const errorsByRow = Object.fromEntries(
    rows.map((row) => [row.key, rowErrors(row, drafts[row.key])]),
  );
  const withErrors = written.find((row) => Object.keys(errorsByRow[row.key]).length > 0);

  const confirm = async () => {
    if (!envelope || !preview) return;
    setApplyError(null);
    const choices: ImportRowChoice[] = rows.map((row) => {
      const action = actionOf(row);
      return {
        key: row.key,
        action,
        currentHash: action === "update" ? row.currentHash : undefined,
        fields: action === "skip" ? undefined : changedFields(row, drafts[row.key]),
      };
    });
    try {
      await apply.mutateAsync({
        items: envelope.items,
        maskedValues: envelope.maskedValues,
        sourceVersion: envelope.schemaVersion,
        rows: choices,
      });
      close();
    } catch (error) {
      setApplyError(scheduleTransferErrorText(error));
    }
  };

  const reading = read.isPending || previewMutation.isPending;
  const busy = reading || apply.isPending;
  const selected = rows.find((row) => row.key === selectedKey) ?? null;
  const reviewing = !!(preview && envelope);

  const describe = (row: PreviewRow) => {
    if (row.status === "blocked")
      return { text: scheduleBlockedText(row.reasonCode), problem: true };
    if (actionOf(row) !== "skip" && Object.keys(errorsByRow[row.key]).length) {
      return { text: t("SCHEDULE_TRANSFER.NEEDS_FIX"), problem: true };
    }
    if (row.status === "same") return { text: t("SCHEDULE_TRANSFER.LINE_SAME") };
    if (row.status === "changed")
      return { text: t("SCHEDULE_TRANSFER.LINE_CHANGED", { count: row.changes?.length ?? 0 }) };
    return { text: t("SCHEDULE_TRANSFER.LINE_NEW") };
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (next) onOpenChange(true);
        else if (!apply.isPending) close();
      }}
    >
      <DialogContent
        className={
          reviewing
            ? "flex h-[min(92vh,820px)] w-[min(96vw,1120px)] max-w-none flex-col gap-0 overflow-hidden p-0"
            : "max-h-[90vh] w-[min(96vw,640px)] max-w-none overflow-y-auto"
        }
      >
        <DialogHeader
          className={
            reviewing ? "flex-row items-center gap-3 space-y-0 border-b px-5 py-3 pe-12" : undefined
          }
        >
          <DialogTitle>{t("SCHEDULE_TRANSFER.IMPORT_TITLE")}</DialogTitle>
          {reviewing ? (
            <div className="flex min-w-0 flex-1 items-center gap-3">
              <span className="flex min-w-0 items-center gap-1.5 rounded-md bg-neutral-100 px-2.5 py-1 text-xs text-medium-emphasis">
                <FileJson aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
                <span className="truncate">{picked?.name}</span>
              </span>
              <SourceLine envelope={envelope} />
              <Button
                type="button"
                size="xs"
                variant="ghost"
                disabled={apply.isPending}
                onClick={() => inputRef.current?.click()}
              >
                {t("os.import-review:IMPORT_FILE_PARTS.REPLACE")}
              </Button>
            </div>
          ) : (
            <DialogDescription>{t("SCHEDULE_TRANSFER.IMPORT_DESCRIPTION")}</DialogDescription>
          )}
        </DialogHeader>

        <input
          ref={inputRef}
          type="file"
          accept=".json,application/json"
          className="hidden"
          aria-label={t("SCHEDULE_TRANSFER.FILE")}
          onChange={(event) => {
            void pick([...(event.target.files ?? [])]);
            event.target.value = "";
          }}
        />

        {reviewing ? (
          <div className="flex min-h-0 flex-1" data-testid="schedule-import-review">
            <ImportReviewList
              rows={rows}
              actions={actions}
              selectedKey={selectedKey}
              describe={describe}
              disabled={apply.isPending}
              onSelect={setSelectedKey}
              onActionChange={(key, action) =>
                setActions((current) => ({ ...current, [key]: action }))
              }
            />
            <div className="flex min-h-0 min-w-0 flex-1 flex-col">
              <ImportSecretChecklist
                missing={preview.secrets.missing}
                duplicate={preview.secrets.duplicates}
                unchecked={preview.secrets.unavailable}
              />
              {selected ? (
                <ImportDetail
                  key={selected.key}
                  row={selected}
                  item={envelope.items[Number(selected.key)]}
                  envelope={envelope}
                  action={actionOf(selected)}
                  drafts={drafts[selected.key] ?? {}}
                  errors={errorsByRow[selected.key]}
                  disabled={apply.isPending}
                  onActionChange={(action) =>
                    setActions((current) => ({ ...current, [selected.key]: action }))
                  }
                  onFieldChange={(field, value) => setDraft(selected.key, field, value)}
                />
              ) : null}
            </div>
          </div>
        ) : (
          <div className="flex flex-col gap-4">
            <ImportSteps current={0} />
            {picked ? (
              <ImportFileCard
                name={picked.name}
                size={picked.size}
                checking={reading}
                disabled={apply.isPending}
                onReplace={() => inputRef.current?.click()}
                onRemove={reset}
              />
            ) : (
              <ImportDropZone
                disabled={busy}
                title={t("SCHEDULE_TRANSFER.DROP_TITLE")}
                ariaLabel={t("SCHEDULE_TRANSFER.DROP_LABEL")}
                onBrowse={() => inputRef.current?.click()}
                onDropFiles={(files) => void pick(files)}
              />
            )}
            {readError ? <ErrorAlert>{readError}</ErrorAlert> : null}
            {previewError && envelope ? (
              <ErrorAlert>
                {previewError}{" "}
                <Button
                  type="button"
                  size="xs"
                  variant="outline"
                  className="ms-2"
                  onClick={() => void runPreview(envelope)}
                >
                  {t("common:RETRY")}
                </Button>
              </ErrorAlert>
            ) : null}
            {reading ? (
              <div className="flex flex-col gap-2">
                <Skeleton className="h-12 w-full" />
                <Skeleton className="h-12 w-full" />
              </div>
            ) : null}
          </div>
        )}

        <DialogFooter
          className={
            reviewing
              ? "flex-row items-center gap-2.5 border-t bg-neutral-50 px-5 py-3 sm:space-x-0"
              : undefined
          }
        >
          {reviewing ? (
            <span className="me-auto flex flex-wrap items-center gap-3 text-sm text-medium-emphasis">
              <span>
                {t("os.import-review:IMPORT_REVIEW_LIST.SELECTED", {
                  count: written.length,
                  total: rows.length,
                })}
              </span>
              {withErrors ? (
                <span className="flex items-center gap-1.5 text-error">
                  <i aria-hidden="true" className="block h-1.5 w-1.5 rounded-full bg-error" />
                  {t("SCHEDULE_TRANSFER.ROW_NEEDS_FIX", { name: withErrors.name ?? "" })}
                </span>
              ) : null}
              {applyError ? (
                <span className="text-error" role="alert">
                  {applyError}
                </span>
              ) : null}
            </span>
          ) : null}
          <Button type="button" variant="outline" disabled={apply.isPending} onClick={close}>
            {t("common:CANCEL")}
          </Button>
          <Button
            type="button"
            disabled={!written.length || busy || !!withErrors}
            onClick={() => void confirm()}
          >
            {apply.isPending ? <Loader2 className="mr-2 h-4 w-4 animate-spin" /> : null}
            {written.length
              ? t("SCHEDULE_TRANSFER.IMPORT_COUNT", { count: written.length })
              : t("SCHEDULE_TRANSFER.IMPORT")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
