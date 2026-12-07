import { useRef, useState, type ReactNode } from "react";
import { AlertTriangle, ChevronDown, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Alert, AlertDescription } from "@/modules/logic/components/ui-kits/alert/alert";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  Collapsible,
  CollapsibleContent,
  CollapsibleTrigger,
} from "@/components/ui-kits/collapsible/collapsible";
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
  ImportDropZone,
  ImportFileCard,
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

type RowProps = Readonly<{
  row: PreviewRow;
  item: ScheduleTransferItem | undefined;
  create: boolean;
  drafts: FieldDrafts;
  errors: FieldDrafts;
  disabled: boolean;
  onCreateChange: (create: boolean) => void;
  onFieldChange: (field: string, value: string) => void;
}>;

/** One schedule of the file: name, status, create or skip, warnings, needed secrets and Check values. */
const ImportRow = ({
  row,
  item,
  create,
  drafts,
  errors,
  disabled,
  onCreateChange,
  onFieldChange,
}: RowProps) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const blocked = row.status === "blocked";
  const name = row.name ?? "";
  const secrets = row.requires.filter((item) => item.kind === "secret").map((item) => item.name);
  const fieldWarningShown = (field: PreviewField) =>
    row.warnings.some(
      (warning) => warning.code === field.warning?.code && warning.field === field.warning?.field,
    );
  return (
    <div className="flex flex-col gap-3 rounded-lg border p-3" data-testid="schedule-import-row">
      <div className="flex flex-wrap items-center gap-2">
        <span className="min-w-0 flex-1 break-words text-sm font-semibold">{name}</span>
        <ImportStatusChip status={row.status} />
        <label className="flex items-center gap-2 text-xs">
          <Checkbox
            checked={create}
            disabled={blocked || disabled}
            aria-label={t("SCHEDULE_TRANSFER.CREATE_ROW", { name })}
            onCheckedChange={(checked) => onCreateChange(checked === true)}
          />
          {t("common:CREATE")}
        </label>
      </div>
      {blocked ? <p className="text-xs">{scheduleBlockedText(row.reasonCode)}</p> : null}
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
      {!blocked && row.fields.length ? (
        <Collapsible className="flex flex-col gap-3">
          <CollapsibleTrigger asChild>
            <Button type="button" size="xs" variant="ghost" className="w-fit gap-1 px-2">
              <ChevronDown className="h-4 w-4" aria-hidden="true" />
              {t("SCHEDULE_TRANSFER.CHECK_VALUES")}
            </Button>
          </CollapsibleTrigger>
          <CollapsibleContent className="flex flex-col gap-3">
            {KEEP_FIELDS.map((path) => {
              const value = keepValue(item, path);
              return value === null ? null : (
                <p key={path} className="break-words text-xs">
                  <span className="font-mono font-semibold">{path}</span> <span>{value}</span>
                </p>
              );
            })}
            {row.fields.map((field) => (
              <FieldCheck
                key={field.field}
                field={fieldWarningShown(field) ? { ...field, warning: null } : field}
                value={drafts[field.field] ?? fieldText(field)}
                error={create ? errors[field.field] : undefined}
                disabled={!create || disabled}
                onChange={(value) => onFieldChange(field.field, value)}
              />
            ))}
          </CollapsibleContent>
        </Collapsible>
      ) : null}
    </div>
  );
};

/** Where the file came from, how many schedules it holds, and the notes that apply to every import. */
const SourceInfo = ({ envelope }: Readonly<{ envelope: Envelope }>) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const source = envelope.source;
  return (
    <div className="flex flex-col gap-1 text-xs text-medium-emphasis">
      <p>
        {source
          ? `${t("SCHEDULE_TRANSFER.SOURCE", {
              environment: source.environment,
              projectName: source.projectName,
            })} · `
          : null}
        {envelope.exportedAt
          ? `${t("SCHEDULE_TRANSFER.EXPORTED_AT", {
              date: formatDate(new Date(envelope.exportedAt)),
            })} · `
          : null}
        {t("SCHEDULE_TRANSFER.ITEM_COUNT", { count: envelope.items.length })}
      </p>
      {envelope.maskedValues.length ? (
        <p>{t("SCHEDULE_TRANSFER.MASKED_NOTE", { count: envelope.maskedValues.length })}</p>
      ) : null}
      <p>{t("SCHEDULE_TRANSFER.SIGNING_SECRET_NOTE")}</p>
      <p className="font-semibold text-high-emphasis">{t("SCHEDULE_TRANSFER.INACTIVE_NOTE")}</p>
    </div>
  );
};

type Props = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
};

/**
 * Import schedules from an export file (story #258 S4): read the file once, show the server's preview, let the user
 * pick create or skip per row and check the Keep + Check values, then queue the import. Nothing is saved before
 * Import; the job checks everything again and creates the schedules inactive.
 */
export const ScheduleImportDialog = ({ open, onOpenChange }: Props) => {
  const { t } = useT(LOGIC_SCHEDULER_MODULE);
  const inputRef = useRef<HTMLInputElement>(null);
  // Bumped on every pick and every reset: an answer for an older file is dropped.
  const ticket = useRef(0);
  const [picked, setPicked] = useState<{ name: string; size: number } | null>(null);
  const [envelope, setEnvelope] = useState<Envelope | null>(null);
  const [preview, setPreview] = useState<ImportPreview | null>(null);
  const [creates, setCreates] = useState<Record<string, boolean>>({});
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
    setCreates({});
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
      setCreates(Object.fromEntries(answer.rows.map((row) => [row.key, row.status === "new"])));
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

  const isCreate = (row: PreviewRow) => row.status === "new" && !!creates[row.key];
  const errorsByRow = Object.fromEntries(
    (preview?.rows ?? []).map((row) => [row.key, rowErrors(row, drafts[row.key])]),
  );
  const hasErrors = (preview?.rows ?? []).some(
    (row) => isCreate(row) && Object.keys(errorsByRow[row.key]).length > 0,
  );

  const confirm = async () => {
    if (!envelope || !preview) return;
    setApplyError(null);
    const rows: ImportRowChoice[] = preview.rows.map((row) => {
      const create = isCreate(row);
      return {
        key: row.key,
        action: create ? "create" : "skip",
        fields: create ? changedFields(row, drafts[row.key]) : undefined,
      };
    });
    try {
      await apply.mutateAsync({
        items: envelope.items,
        maskedValues: envelope.maskedValues,
        sourceVersion: envelope.schemaVersion,
        rows,
      });
      close();
    } catch (error) {
      setApplyError(scheduleTransferErrorText(error));
    }
  };

  const reading = read.isPending || previewMutation.isPending;
  const busy = reading || apply.isPending;
  const createCount = preview?.rows.filter(isCreate).length;

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (next) onOpenChange(true);
        else if (!apply.isPending) close();
      }}
    >
      <DialogContent className="max-h-[90vh] w-[min(96vw,900px)] max-w-none overflow-y-auto">
        <DialogHeader>
          <DialogTitle>{t("SCHEDULE_TRANSFER.IMPORT_TITLE")}</DialogTitle>
          <DialogDescription>{t("SCHEDULE_TRANSFER.IMPORT_DESCRIPTION")}</DialogDescription>
        </DialogHeader>

        <div className="flex flex-col gap-4">
          <ImportSteps current={preview ? 1 : 0} />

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

          {preview && envelope ? (
            <div className="flex flex-col gap-3" data-testid="schedule-import-review">
              <SourceInfo envelope={envelope} />
              <ImportSecretChecklist
                missing={preview.secrets.missing}
                duplicate={preview.secrets.duplicates}
                unchecked={preview.secrets.unavailable}
              />
              {preview.rows.map((row) => (
                <ImportRow
                  key={row.key}
                  row={row}
                  item={envelope.items[Number(row.key)]}
                  create={isCreate(row)}
                  drafts={drafts[row.key] ?? {}}
                  errors={errorsByRow[row.key]}
                  disabled={apply.isPending}
                  onCreateChange={(create) =>
                    setCreates((current) => ({ ...current, [row.key]: create }))
                  }
                  onFieldChange={(field, value) => setDraft(row.key, field, value)}
                />
              ))}
            </div>
          ) : null}

          {applyError ? <ErrorAlert>{applyError}</ErrorAlert> : null}
        </div>

        <DialogFooter>
          <Button type="button" variant="outline" disabled={apply.isPending} onClick={close}>
            {t("common:CANCEL")}
          </Button>
          <Button
            type="button"
            disabled={!createCount || busy || hasErrors}
            onClick={() => void confirm()}
          >
            {apply.isPending ? <Loader2 className="mr-2 h-4 w-4 animate-spin" /> : null}
            {t("SCHEDULE_TRANSFER.IMPORT")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
