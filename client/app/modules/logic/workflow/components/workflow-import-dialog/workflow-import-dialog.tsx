import { useRef, useState, type ReactNode } from "react";
import { AlertTriangle, FileJson, Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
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
import {
  ImportActionSelect,
  ImportChangeLegend,
  ImportDropZone,
  ImportFileCard,
  ImportReviewList,
  ImportSecretChecklist,
  ImportStatusChip,
  ImportSteps,
  defaultImportAction,
  type ImportAction,
  type ImportPreview,
  type ImportRowChoice,
  type JsonValue,
  type PreviewField,
  type PreviewRow,
  type PreviewWarning,
} from "@/components/import-review";
import { transferErrorBody } from "@/components/data-transfer/data-transfer.service";
import {
  TRANSFER_REVIEW_AGAIN_CODES,
  type TransferImportPreview,
  type TransferStoredFile,
} from "@/components/data-transfer/transfer-import";
import { cn, formatDate } from "@/lib/utils";
import {
  useWorkflowImport,
  workflowBlockedText,
  workflowTransferErrorText,
  workflowWarningText,
} from "@/modules/logic/workflow/hooks/use-workflow-transfer";
import type { WorkflowTransferItem } from "@/modules/logic/workflow/types/workflow.service.type";
import { WorkflowCompareCanvas, type CompareItem } from "./workflow-compare-canvas";
import {
  readChanges,
  removedOnly,
  withoutRemoved,
  type ChangeLine,
  type ChangeMark,
} from "./workflow-import-changes";

const LOGIC_WORKFLOW_MODULE = "logic.workflow";

/** The Select value that keeps the file's value (nothing is sent for the field). */
const KEEP_FILE_VALUE = "__file__";

type Envelope = TransferImportPreview<WorkflowTransferItem>;
type FieldValues = Record<string, Record<string, JsonValue>>;

const display = (value: JsonValue): string | null => {
  if (value === null || value === undefined) return null;
  return typeof value === "string" ? value : JSON.stringify(value);
};

/** A value as shown; null for no value (missing, empty text, empty list or object). */
const shownText = (value: JsonValue): string | null => {
  if (value === null || value === undefined || value === "") return null;
  if (Array.isArray(value)) return value.length ? value.join(", ") : null;
  if (typeof value === "object") return Object.keys(value).length ? JSON.stringify(value) : null;
  return String(value);
};

const WarningLine = ({ warning }: Readonly<{ warning: PreviewWarning }>) => (
  <li className="flex items-start gap-1.5 text-xs">
    <AlertTriangle aria-hidden="true" className="mt-0.5 h-3.5 w-3.5 shrink-0 text-warning-700" />
    <span>{workflowWarningText(warning)}</span>
  </li>
);

type FieldProps = Readonly<{
  field: PreviewField;
  /** The field in words: the step's name and the setting, e.g. "Send email · organizationId". */
  label: string;
  chosen: JsonValue;
  disabled: boolean;
  onChoose: (value: JsonValue) => void;
}>;

/** One Keep + Check field as a row: its name, the value it will have, and a picker when there is a choice. */
const FieldCheck = ({ field, label, chosen, disabled, onChoose }: FieldProps) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  const options = field.options ?? [];
  const selected = options.findIndex((option) => option.value === chosen);
  const fileText = display(field.fileValue);
  const missing = field.warning?.code === "REFERENCE_MISSING" && selected < 0;
  const here = shownText(field.targetValue);
  const file = shownText(field.fileValue);
  return (
    <div className="flex flex-col gap-1 px-3 py-2.5" data-testid="workflow-import-field">
      <div className="flex items-center gap-3">
        <span className="w-48 shrink-0 truncate text-xs text-medium-emphasis" title={label}>
          {label}
        </span>
        {options.length ? (
          <Select
            disabled={disabled}
            value={selected >= 0 ? String(selected) : KEEP_FILE_VALUE}
            onValueChange={(value) =>
              onChoose(value === KEEP_FILE_VALUE ? undefined : options[Number(value)].value)
            }
          >
            <SelectTrigger
              aria-label={label}
              className={cn("h-8 max-w-xs flex-1 text-xs", missing && "border-error")}
            >
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={KEEP_FILE_VALUE}>
                {t("WORKFLOW_TRANSFER.KEEP_FILE_VALUE", { value: fileText ?? "" })}
              </SelectItem>
              {options.map((option, index) => (
                <SelectItem key={`${field.field}-${index}`} value={String(index)}>
                  {option.label ?? display(option.value)}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        ) : (
          <span className="min-w-0 flex-1 break-all font-mono text-xs">
            {here !== null && here !== file ? (
              <>
                <del className="rounded-sm bg-error/10 px-1 text-error">{here}</del>
                {" → "}
                <ins className="rounded-sm bg-success/10 px-1 text-success no-underline">
                  {file ?? "—"}
                </ins>
              </>
            ) : (
              (file ?? "—")
            )}
          </span>
        )}
      </div>
      {field.warning ? (
        <p className={cn("ps-[204px] text-xs", missing ? "text-error" : "text-medium-emphasis")}>
          {workflowWarningText(field.warning)}
          {missing ? ` ${t("WORKFLOW_TRANSFER.REFERENCE_MISSING_HINT")}` : null}
        </p>
      ) : null}
    </div>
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

/** A Keep + Check field needs the user only when there is a choice, a warning, or the value here differs. */
const needsLook = (field: PreviewField) =>
  !!field.options?.length ||
  !!field.warning ||
  shownText(field.targetValue) !== shownText(field.fileValue);

const FIELD_PATH = /^nodes\[([^\]]+)\]\.parameters\.(.+)$/;

/** "organizationId" → "organization", "webhookUrl" → "webhook url". */
const words = (path: string) => {
  const last = path.split(".").pop() ?? path;
  const spaced = last.replace(/([a-z0-9])([A-Z])/g, "$1 $2").toLowerCase();
  return spaced.endsWith(" id") ? spaced.slice(0, -3) : spaced;
};

/** "nodes[<id>].parameters.organizationId" → "<step name> · organization"; other paths in words. */
const fieldLabel = (field: string, item: WorkflowTransferItem | undefined) => {
  const match = FIELD_PATH.exec(field);
  if (!match) return words(field);
  const nodes = (item?.nodes as { id?: string; name?: string }[] | undefined) ?? [];
  const name = nodes.find((node) => node.id === match[1])?.name ?? match[1];
  return `${name} · ${words(match[2])}`;
};

/** The first thing that stops a written row from importing cleanly: a missing reference with no value picked. */
const rowProblem = (row: PreviewRow, values: Record<string, JsonValue> | undefined) =>
  row.fields.find(
    (field) => field.warning?.code === "REFERENCE_MISSING" && values?.[field.field] === undefined,
  );

const toRowChoices = (
  rows: ImportPreview["rows"],
  actions: Record<string, ImportAction>,
  fieldValues: FieldValues,
): ImportRowChoice[] =>
  rows.map((row) => {
    const action = row.status === "blocked" ? "skip" : (actions[row.key] ?? "skip");
    const fields = fieldValues[row.key];
    return {
      key: row.key,
      action,
      currentHash: action === "update" ? row.currentHash : undefined,
      fields: action !== "skip" && fields && Object.keys(fields).length ? fields : undefined,
    };
  });

type DetailProps = Readonly<{
  row: PreviewRow;
  item: WorkflowTransferItem | undefined;
  action: ImportAction;
  fieldValues: Record<string, JsonValue>;
  disabled: boolean;
  onActionChange: (action: ImportAction) => void;
  onFieldChange: (field: string, value: JsonValue) => void;
}>;

/** The change list under the canvases: one line per change, old value struck through → new value. */
const ChangeList = ({ lines }: Readonly<{ lines: ChangeLine[] }>) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  const empty = t("os.import-review:IMPORT_REVIEW_LIST.EMPTY");
  const dot: Record<ChangeMark, string> = {
    added: "bg-success",
    changed: "bg-warning-500",
    removed: "bg-error",
  };
  const what = (line: ChangeLine) => {
    if (line.field) return line.field;
    const connection = line.subject.includes(" → ");
    if (line.mark === "added")
      return t(
        connection
          ? "os.import-review:IMPORT_REVIEW_LIST.CONNECTION_ADDED"
          : "os.import-review:IMPORT_REVIEW_LIST.STEP_ADDED",
      );
    return t(
      connection
        ? "os.import-review:IMPORT_REVIEW_LIST.CONNECTION_REMOVED"
        : "os.import-review:IMPORT_REVIEW_LIST.STEP_REMOVED",
    );
  };
  return (
    <ul className="flex flex-col" data-testid="workflow-import-changes">
      {lines.map((line) => (
        <li
          key={line.key}
          className="grid grid-cols-[10px_200px_minmax(0,1fr)] items-center gap-3 border-t px-5 py-2.5 text-sm"
        >
          <i aria-hidden="true" className={`block h-2 w-2 rounded-full ${dot[line.mark]}`} />
          <span className="flex min-w-0 flex-col">
            <span className="truncate font-medium">
              {line.subject || t("WORKFLOW_TRANSFER.WORKFLOW")}
            </span>
            <span className="truncate text-xs text-medium-emphasis">{what(line)}</span>
          </span>
          {line.mark === "changed" ? (
            <span className="flex min-w-0 items-center gap-2.5 font-mono text-xs">
              <del className="truncate rounded-sm bg-error/10 px-1.5 py-0.5 text-error">
                {line.before ?? empty}
              </del>
              <span aria-hidden="true" className="text-low-emphasis">
                →
              </span>
              <ins className="truncate rounded-sm bg-success/10 px-1.5 py-0.5 text-success no-underline">
                {line.after ?? empty}
              </ins>
            </span>
          ) : (
            <span />
          )}
        </li>
      ))}
    </ul>
  );
};

/** The selected workflow: header with its action, the canvases, and the changes and values below. */
const ImportDetail = ({
  row,
  item,
  action,
  fieldValues,
  disabled,
  onActionChange,
  onFieldChange,
}: DetailProps) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  const matched = row.status === "changed" || row.status === "same";
  const { lines, nodeMarks, edgeMarks } = readChanges(row.changes, row.current, row.incoming);
  const writes = action !== "skip";
  const fields = writes ? row.fields.filter(needsLook) : [];
  const warnings = writes
    ? row.warnings.filter(
        (warning) =>
          !row.fields.some((f) => f.warning?.code === warning.code && f.field === warning.field) &&
          !(warning.code === "SAME_NAME_EXISTS" && matched && action !== "copy"),
      )
    : [];
  const name = row.name ?? "";

  let canvases: ReactNode = null;
  if (row.status === "same" && row.current) {
    canvases = (
      <div className="min-w-0 flex-1">
        <WorkflowCompareCanvas
          item={row.current as CompareItem}
          title={t("WORKFLOW_TRANSFER.HERE_NOW")}
        />
      </div>
    );
  } else if (row.current && row.incoming) {
    canvases = (
      <>
        <div className="min-w-0 flex-1 border-r">
          <WorkflowCompareCanvas
            item={row.current as CompareItem}
            title={t("WORKFLOW_TRANSFER.HERE_NOW")}
            nodeMarks={removedOnly(nodeMarks)}
            edgeMarks={removedOnly(edgeMarks)}
          />
        </div>
        <div className="min-w-0 flex-1">
          <WorkflowCompareCanvas
            item={row.incoming as CompareItem}
            title={t("WORKFLOW_TRANSFER.AFTER_IMPORT")}
            tone="primary"
            nodeMarks={withoutRemoved(nodeMarks)}
            edgeMarks={withoutRemoved(edgeMarks)}
          />
        </div>
      </>
    );
  } else if (item && row.status !== "blocked") {
    canvases = (
      <div className="min-w-0 flex-1">
        <WorkflowCompareCanvas
          item={item as CompareItem}
          title={t("WORKFLOW_TRANSFER.IN_THE_FILE")}
          tone="primary"
        />
      </div>
    );
  }

  return (
    <div className="flex min-h-0 min-w-0 flex-1 flex-col" data-testid="workflow-import-row">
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
        {canvases && lines.length ? <ImportChangeLegend /> : null}
      </div>

      {row.status === "blocked" ? (
        <p className="px-5 py-4 text-sm">{workflowBlockedText(row.reasonCode)}</p>
      ) : null}

      {canvases ? <div className="flex min-h-[240px] flex-1">{canvases}</div> : null}

      <div className="max-h-[42%] shrink-0 overflow-y-auto border-t">
        {warnings.length || fields.length ? (
          <div className="flex flex-col gap-3 px-5 py-3">
            {fields.length ? (
              <p className="text-sm font-semibold">
                {t("os.import-review:IMPORT_REVIEW_LIST.VALUES_HERE")}
              </p>
            ) : null}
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
            {fields.length ? (
              <div className="divide-y rounded-lg border bg-card text-card-foreground">
                {fields.map((field) => (
                  <FieldCheck
                    key={field.field}
                    field={field}
                    label={fieldLabel(field.field, item)}
                    chosen={fieldValues[field.field]}
                    disabled={action === "skip" || disabled}
                    onChoose={(value) => onFieldChange(field.field, value)}
                  />
                ))}
              </div>
            ) : null}
          </div>
        ) : null}
        {matched ? (
          <>
            <p className="flex items-center gap-2 px-5 pb-2 pt-3 text-sm font-semibold">
              {t("os.import-review:IMPORT_REVIEW_LIST.CHANGES")}
              <span className="font-medium text-medium-emphasis">{lines.length}</span>
            </p>
            {lines.length ? (
              <ChangeList lines={lines} />
            ) : (
              <p className="px-5 pb-3 text-sm text-medium-emphasis">
                {t("os.import-review:IMPORT_REVIEW_LIST.SAME_HERE")}
              </p>
            )}
          </>
        ) : null}
      </div>
    </div>
  );
};

type Props = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
};

/**
 * Import workflows from an export file (story #258 S3, revision 2026-12-13): read the file, show the server's preview
 * as a list next to a side-by-side canvas compare of the selected workflow, let the user choose create, update, copy
 * or skip per row and the Keep + Check values, then queue the import. Nothing is saved before Import; the job checks
 * everything again, and an update of a workflow changed since the review fails that row.
 */
export const WorkflowImportDialog = ({ open, onOpenChange }: Props) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  const inputRef = useRef<HTMLInputElement>(null);
  // Bumped on every pick and every reset: an answer for an older file is dropped.
  const ticket = useRef(0);
  const [picked, setPicked] = useState<{ name: string; size: number } | null>(null);
  const [stored, setStored] = useState<TransferStoredFile | null>(null);
  const [envelope, setEnvelope] = useState<Envelope | null>(null);
  const [preview, setPreview] = useState<ImportPreview | null>(null);
  const [actions, setActions] = useState<Record<string, ImportAction>>({});
  const [selectedKey, setSelectedKey] = useState<string | null>(null);
  const [fieldValues, setFieldValues] = useState<FieldValues>({});
  const [readError, setReadError] = useState<string | null>(null);
  const [previewError, setPreviewError] = useState<string | null>(null);
  const [applyError, setApplyError] = useState<string | null>(null);
  const { read, preview: previewMutation, apply } = useWorkflowImport();

  const reset = () => {
    ticket.current += 1;
    setPicked(null);
    setStored(null);
    setEnvelope(null);
    setPreview(null);
    setActions({});
    setSelectedKey(null);
    setFieldValues({});
    setReadError(null);
    setPreviewError(null);
    setApplyError(null);
  };

  const close = () => {
    reset();
    onOpenChange(false);
  };

  const show = (answer: Envelope) => {
    setEnvelope(answer);
    setPreview(answer);
    setActions(Object.fromEntries(answer.rows.map((row) => [row.key, defaultImportAction(row)])));
    setSelectedKey(answer.rows[0]?.key ?? null);
    setFieldValues({});
  };

  /** Previews the stored file again: after a retry, or when apply answered that something changed since. */
  const runPreview = async (file: TransferStoredFile, mine = ticket.current) => {
    setPreviewError(null);
    try {
      const answer = await previewMutation.mutateAsync(file);
      if (mine === ticket.current) show(answer);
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
    let next: TransferStoredFile;
    try {
      next = await read.mutateAsync(chosen);
    } catch (error) {
      if (mine !== ticket.current) return;
      setPicked(null);
      setReadError(workflowTransferErrorText(error));
      return;
    }
    if (mine !== ticket.current) return;
    setStored(next);
    await runPreview(next, mine);
  };

  const setFieldValue = (key: string, field: string, value: JsonValue) =>
    setFieldValues((current) => withFieldValue(current, key, field, value));

  const confirm = async () => {
    if (!envelope || !preview) return;
    setApplyError(null);
    try {
      await apply.mutateAsync({
        fileId: envelope.fileId,
        contentHash: envelope.contentHash,
        rows: toRowChoices(preview.rows, actions, fieldValues),
      });
      close();
    } catch (error) {
      setApplyError(workflowTransferErrorText(error));
      const code = transferErrorBody(error)?.code;
      if (code && TRANSFER_REVIEW_AGAIN_CODES.has(code))
        await runPreview({ fileId: envelope.fileId });
    }
  };

  const reading = read.isPending || previewMutation.isPending;
  const busy = reading || apply.isPending;
  const rows = preview?.rows ?? [];
  const written = rows.filter(
    (row) => row.status !== "blocked" && (actions[row.key] ?? "skip") !== "skip",
  );
  const problem = written
    .map((row) => ({ row, field: rowProblem(row, fieldValues[row.key]) }))
    .find((p) => p.field);
  const selected = rows.find((row) => row.key === selectedKey) ?? null;
  const reviewing = !!(preview && envelope);

  const describe = (row: PreviewRow) => {
    if (row.status === "blocked")
      return { text: workflowBlockedText(row.reasonCode), problem: true };
    if ((actions[row.key] ?? "skip") !== "skip" && rowProblem(row, fieldValues[row.key])) {
      return { text: t("WORKFLOW_TRANSFER.NEEDS_VALUE"), problem: true };
    }
    if (row.status === "same") return { text: t("WORKFLOW_TRANSFER.LINE_SAME") };
    if (row.status === "changed")
      return { text: t("WORKFLOW_TRANSFER.LINE_CHANGED", { count: row.changes?.length ?? 0 }) };
    return { text: t("WORKFLOW_TRANSFER.LINE_NEW") };
  };

  return (
    <Dialog open={open} onOpenChange={(next) => (next ? onOpenChange(true) : close())}>
      <DialogContent
        className={
          reviewing
            ? "flex h-[min(92vh,880px)] w-[min(96vw,1280px)] max-w-none flex-col gap-0 overflow-hidden p-0"
            : "max-h-[90vh] w-[min(96vw,640px)] max-w-none overflow-y-auto"
        }
      >
        <DialogHeader
          className={
            reviewing ? "flex-row items-center gap-3 space-y-0 border-b px-5 py-3 pe-12" : undefined
          }
        >
          <DialogTitle>{t("WORKFLOW_TRANSFER.IMPORT_TITLE")}</DialogTitle>
          {reviewing ? (
            <ReviewHeader
              name={picked?.name ?? ""}
              envelope={envelope}
              disabled={apply.isPending}
              onReplace={() => inputRef.current?.click()}
            />
          ) : (
            <DialogDescription>{t("WORKFLOW_TRANSFER.IMPORT_DESCRIPTION")}</DialogDescription>
          )}
        </DialogHeader>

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

        {reviewing ? (
          <div className="flex min-h-0 flex-1" data-testid="workflow-import-review">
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
                  action={actions[selected.key] ?? "skip"}
                  fieldValues={fieldValues[selected.key] ?? {}}
                  disabled={apply.isPending}
                  onActionChange={(action) =>
                    setActions((current) => ({ ...current, [selected.key]: action }))
                  }
                  onFieldChange={(field, value) => setFieldValue(selected.key, field, value)}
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
                title={t("WORKFLOW_TRANSFER.DROP_TITLE")}
                ariaLabel={t("WORKFLOW_TRANSFER.DROP_LABEL")}
                onBrowse={() => inputRef.current?.click()}
                onDropFiles={(files) => void pick(files)}
              />
            )}
            {readError ? <Banner variant="destructive">{readError}</Banner> : null}
            {previewError && stored ? (
              <Banner variant="destructive">
                {previewError}{" "}
                <Button
                  type="button"
                  size="xs"
                  variant="outline"
                  className="ms-2"
                  onClick={() => void runPreview(stored)}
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
          </div>
        )}

        <DialogFooter
          className={
            reviewing
              ? "flex-row items-center gap-2.5 border-t bg-muted/50 px-5 py-3 sm:space-x-0"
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
              {problem ? (
                <span className="flex items-center gap-1.5 text-error">
                  <i aria-hidden="true" className="block h-1.5 w-1.5 rounded-full bg-error" />
                  {t("WORKFLOW_TRANSFER.ROW_NEEDS_VALUE", { name: problem.row.name ?? "" })}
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
            disabled={!written.length || !!problem || busy}
            onClick={() => void confirm()}
          >
            {apply.isPending ? <Loader2 className="mr-2 h-4 w-4 animate-spin" /> : null}
            {written.length
              ? t("WORKFLOW_TRANSFER.IMPORT_COUNT", { count: written.length })
              : t("WORKFLOW_TRANSFER.IMPORT")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};

/** The file name, where it came from, and Replace, in one line next to the title. */
const ReviewHeader = ({
  name,
  envelope,
  disabled,
  onReplace,
}: Readonly<{ name: string; envelope: Envelope; disabled: boolean; onReplace: () => void }>) => {
  const { t } = useT(LOGIC_WORKFLOW_MODULE);
  return (
    <div className="flex min-w-0 flex-1 items-center gap-3">
      <span className="flex min-w-0 items-center gap-1.5 rounded-md bg-muted px-2.5 py-1 text-xs text-medium-emphasis">
        <FileJson aria-hidden="true" className="h-3.5 w-3.5 shrink-0" />
        <span className="truncate">{name}</span>
      </span>
      <SourceLine envelope={envelope} />
      <Button type="button" size="xs" variant="ghost" disabled={disabled} onClick={onReplace}>
        {t("os.import-review:IMPORT_FILE_PARTS.REPLACE")}
      </Button>
    </div>
  );
};
