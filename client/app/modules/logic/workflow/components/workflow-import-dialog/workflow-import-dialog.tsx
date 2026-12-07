import { useRef, useState } from "react";
import { AlertTriangle, ChevronDown, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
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
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Switch } from "@/components/ui-kits/switch/switch";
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
import {
  useWorkflowImport,
  workflowBlockedText,
  workflowTransferErrorText,
  workflowWarningText,
} from "@/modules/logic/workflow/hooks/use-workflow-transfer";
import type { WorkflowTransferItem } from "@/modules/logic/workflow/types/workflow.service.type";

const LOGIC_WORKFLOW_MODULE = "logic.workflow";

/** The Select value that keeps the file's value (nothing is sent for the field). */
const KEEP_FILE_VALUE = "__file__";

type Envelope = UnwrappedEnvelope<WorkflowTransferItem>;
type FieldValues = Record<string, Record<string, JsonValue>>;

const display = (value: JsonValue): string | null => {
  if (value === null || value === undefined) return null;
  return typeof value === "string" ? value : JSON.stringify(value);
};

const WarningLine = ({ warning }: Readonly<{ warning: PreviewWarning }>) => (
  <li className="flex items-start gap-1.5 text-xs">
    <AlertTriangle aria-hidden="true" className="mt-0.5 h-3.5 w-3.5 shrink-0 text-warning-700" />
    <span>{workflowWarningText(warning)}</span>
  </li>
);

type FieldProps = Readonly<{
  field: PreviewField;
  chosen: JsonValue;
  disabled: boolean;
  onChoose: (value: JsonValue) => void;
}>;

/** One Keep + Check field: the file value next to the target value, or a picker of target values. */
const FieldCheck = ({ field, chosen, disabled, onChoose }: FieldProps) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  const options = field.options ?? [];
  const selected = options.findIndex((option) => option.value === chosen);
  return (
    <div className="flex flex-col gap-1.5 rounded-md border p-3">
      <p className="break-all font-mono text-xs font-semibold">{field.field}</p>
      {options.length ? (
        <Select
          disabled={disabled}
          value={selected >= 0 ? String(selected) : KEEP_FILE_VALUE}
          onValueChange={(value) =>
            onChoose(value === KEEP_FILE_VALUE ? undefined : options[Number(value)].value)
          }
        >
          <SelectTrigger aria-label={field.field} className="h-9 text-xs">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value={KEEP_FILE_VALUE}>
              {t("WORKFLOW_TRANSFER.KEEP_FILE_VALUE", { value: display(field.fileValue) ?? "" })}
            </SelectItem>
            {options.map((option, index) => (
              <SelectItem key={`${field.field}-${index}`} value={String(index)}>
                {option.label ?? display(option.value)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      ) : (
        <ImportValuePair mine={display(field.targetValue)} incoming={display(field.fileValue)} />
      )}
      {field.warning ? (
        <ul>
          <WarningLine warning={field.warning} />
        </ul>
      ) : null}
      {field.warning?.code === "REFERENCE_MISSING" ? (
        <p className="text-xs font-semibold">{t("WORKFLOW_TRANSFER.REFERENCE_MISSING_HINT")}</p>
      ) : null}
    </div>
  );
};

type RowProps = Readonly<{
  row: PreviewRow;
  create: boolean;
  fieldValues: Record<string, JsonValue>;
  disabled: boolean;
  onCreateChange: (create: boolean) => void;
  onFieldChange: (field: string, value: JsonValue) => void;
}>;

/** One workflow of the file: name, status, create or skip, warnings and its Keep + Check fields. */
const ImportRow = ({
  row,
  create,
  fieldValues,
  disabled,
  onCreateChange,
  onFieldChange,
}: RowProps) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  const blocked = row.status === "blocked";
  const name = row.name ?? "";
  // A field's own warning is shown with the field, not twice.
  const warnings = row.warnings.filter(
    (warning) =>
      !row.fields.some((f) => f.warning?.code === warning.code && f.field === warning.field),
  );
  const hasDetails = warnings.length > 0 || row.fields.length > 0;
  return (
    <Collapsible
      defaultOpen
      className="flex flex-col gap-3 rounded-lg border p-3"
      data-testid="workflow-import-row"
    >
      <div className="flex flex-wrap items-center gap-2">
        <span className="min-w-0 flex-1 break-words text-sm font-semibold">{name}</span>
        <ImportStatusChip status={row.status} />
        <label className="flex items-center gap-2 text-xs">
          <Switch
            size="sm"
            checked={create}
            disabled={blocked || disabled}
            aria-label={t("WORKFLOW_TRANSFER.CREATE_ROW", { name })}
            onCheckedChange={onCreateChange}
          />
          {t("common:CREATE")}
        </label>
        {hasDetails ? (
          <CollapsibleTrigger asChild>
            <Button
              type="button"
              size="xs"
              variant="ghost"
              className="px-2"
              aria-label={t("WORKFLOW_TRANSFER.DETAILS", { name })}
            >
              <ChevronDown className="h-4 w-4" aria-hidden="true" />
            </Button>
          </CollapsibleTrigger>
        ) : null}
      </div>
      {blocked ? <p className="text-xs">{workflowBlockedText(row.reasonCode)}</p> : null}
      {hasDetails ? (
        <CollapsibleContent className="flex flex-col gap-3">
          {warnings.length ? (
            <ul className="flex flex-col gap-1">
              {warnings.map((warning, index) => (
                <WarningLine
                  key={`${warning.code}-${warning.field ?? ""}-${index}`}
                  warning={warning}
                />
              ))}
            </ul>
          ) : null}
          {row.fields.map((field) => (
            <FieldCheck
              key={field.field}
              field={field}
              chosen={fieldValues[field.field]}
              disabled={!create || disabled}
              onChoose={(value) => onFieldChange(field.field, value)}
            />
          ))}
        </CollapsibleContent>
      ) : null}
    </Collapsible>
  );
};

/** The file's source project and export date, when the file has them. */
const SourceLine = ({ envelope }: Readonly<{ envelope: Envelope }>) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  const { source, exportedAt } = envelope;
  const parts = [
    source
      ? t("WORKFLOW_TRANSFER.SOURCE", {
          environment: source.environment,
          projectName: source.projectName,
        })
      : null,
    exportedAt
      ? t("WORKFLOW_TRANSFER.EXPORTED_AT", { date: formatDate(new Date(exportedAt)) })
      : null,
  ].filter(Boolean);
  if (!parts.length) return null;
  return <p className="text-xs text-medium-emphasis">{parts.join(" · ")}</p>;
};

const withFieldValue = (
  current: FieldValues,
  key: string,
  field: string,
  value: JsonValue,
): FieldValues => {
  const row = { ...current[key] };
  if (value === undefined) delete row[field];
  else row[field] = value;
  return { ...current, [key]: row };
};

const toRowChoices = (
  rows: ImportPreview["rows"],
  creates: Record<string, boolean>,
  fieldValues: FieldValues,
): ImportRowChoice[] =>
  rows.map((row) => {
    const create = row.status === "new" && !!creates[row.key];
    const fields = fieldValues[row.key];
    return {
      key: row.key,
      action: create ? "create" : "skip",
      fields: create && fields && Object.keys(fields).length ? fields : undefined,
    };
  });

type Props = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
};

/**
 * Import workflows from an export file (story #258 S3): read the file, show the server's preview, let the user
 * pick create or skip per row and change the Keep + Check fields, then queue the import. Nothing is saved before
 * Import; the job checks everything again.
 */
export const WorkflowImportDialog = ({ open, onOpenChange }: Props) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  const inputRef = useRef<HTMLInputElement>(null);
  // Bumped on every pick and every reset: an answer for an older file is dropped.
  const ticket = useRef(0);
  const [picked, setPicked] = useState<{ name: string; size: number } | null>(null);
  const [envelope, setEnvelope] = useState<Envelope | null>(null);
  const [preview, setPreview] = useState<ImportPreview | null>(null);
  const [creates, setCreates] = useState<Record<string, boolean>>({});
  const [fieldValues, setFieldValues] = useState<FieldValues>({});
  const [readError, setReadError] = useState<string | null>(null);
  const [previewError, setPreviewError] = useState<string | null>(null);
  const [applyError, setApplyError] = useState<string | null>(null);
  const { read, preview: previewMutation, apply } = useWorkflowImport();

  const reset = () => {
    ticket.current += 1;
    setPicked(null);
    setEnvelope(null);
    setPreview(null);
    setCreates({});
    setFieldValues({});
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
      if (mine === ticket.current) setPreviewError(workflowTransferErrorText(error));
    }
  };

  const pick = async (files: File[]) => {
    reset();
    const mine = ticket.current;
    const chosen = files[0];
    if (!chosen) return;
    if (files.length > 1) {
      setReadError(t("WORKFLOW_TRANSFER.ONE_FILE"));
      return;
    }
    setPicked({ name: chosen.name, size: chosen.size });
    let next: Envelope;
    try {
      next = await read.mutateAsync(chosen);
    } catch (error) {
      if (mine !== ticket.current) return;
      setPicked(null);
      setReadError(workflowTransferErrorText(error));
      return;
    }
    if (mine !== ticket.current) return;
    setEnvelope(next);
    await runPreview(next, mine);
  };

  const setFieldValue = (key: string, field: string, value: JsonValue) =>
    setFieldValues((current) => withFieldValue(current, key, field, value));

  const confirm = async () => {
    if (!envelope || !preview) return;
    setApplyError(null);
    const rows = toRowChoices(preview.rows, creates, fieldValues);
    try {
      await apply.mutateAsync({
        items: envelope.items,
        maskedValues: envelope.maskedValues,
        sourceVersion: envelope.schemaVersion,
        rows,
      });
      close();
    } catch (error) {
      setApplyError(workflowTransferErrorText(error));
    }
  };

  const reading = read.isPending || previewMutation.isPending;
  const busy = reading || apply.isPending;
  const createCount = preview?.rows.filter(
    (row) => row.status === "new" && creates[row.key],
  ).length;

  return (
    <Dialog open={open} onOpenChange={(next) => (next ? onOpenChange(true) : close())}>
      <DialogContent className="max-h-[90vh] w-[min(96vw,900px)] max-w-none overflow-y-auto">
        <DialogHeader>
          <DialogTitle>{t("WORKFLOW_TRANSFER.IMPORT_TITLE")}</DialogTitle>
          <DialogDescription>{t("WORKFLOW_TRANSFER.IMPORT_DESCRIPTION")}</DialogDescription>
        </DialogHeader>

        <div className="flex flex-col gap-4">
          <ImportSteps current={preview ? 1 : 0} />

          <input
            ref={inputRef}
            type="file"
            accept=".json,application/json"
            className="hidden"
            aria-label={t("WORKFLOW_TRANSFER.FILE")}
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
              title={t("WORKFLOW_TRANSFER.DROP_TITLE")}
              ariaLabel={t("WORKFLOW_TRANSFER.DROP_LABEL")}
              onBrowse={() => inputRef.current?.click()}
              onDropFiles={(files) => void pick(files)}
            />
          )}

          {readError ? <Banner variant="destructive">{readError}</Banner> : null}

          {previewError && envelope ? (
            <Banner variant="destructive">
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
            </Banner>
          ) : null}

          {reading ? (
            <div className="flex flex-col gap-2">
              <Skeleton className="h-12 w-full" />
              <Skeleton className="h-12 w-full" />
            </div>
          ) : null}

          {preview && envelope ? (
            <div className="flex flex-col gap-3" data-testid="workflow-import-review">
              <SourceLine envelope={envelope} />
              <ImportSecretChecklist
                missing={preview.secrets.missing}
                duplicate={preview.secrets.duplicates}
                unchecked={preview.secrets.unavailable}
              />
              {preview.rows.map((row) => (
                <ImportRow
                  key={row.key}
                  row={row}
                  create={row.status === "new" && !!creates[row.key]}
                  fieldValues={fieldValues[row.key] ?? {}}
                  disabled={apply.isPending}
                  onCreateChange={(create) =>
                    setCreates((current) => ({ ...current, [row.key]: create }))
                  }
                  onFieldChange={(field, value) => setFieldValue(row.key, field, value)}
                />
              ))}
            </div>
          ) : null}

          {applyError ? <Banner variant="destructive">{applyError}</Banner> : null}
        </div>

        <DialogFooter>
          <Button type="button" variant="outline" disabled={apply.isPending} onClick={close}>
            {t("common:CANCEL")}
          </Button>
          <Button type="button" disabled={!createCount || busy} onClick={() => void confirm()}>
            {apply.isPending ? <Loader2 className="mr-2 h-4 w-4 animate-spin" /> : null}
            {t("WORKFLOW_TRANSFER.IMPORT")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
