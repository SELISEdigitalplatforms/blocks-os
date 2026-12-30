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
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  ImportActionSelect,
  ImportDropZone,
  ImportFileCard,
  ImportReviewList,
  defaultImportAction,
  type ImportAction,
  ImportSecretChecklist,
  ImportStatusChip,
  ImportSteps,
  type ImportPreview,
  type ImportRowChoice,
  type PreviewRow,
  type PreviewWarning,
} from "@/components/import-review";
import { transferErrorBody } from "@/components/data-transfer/data-transfer.service";
import {
  TRANSFER_REVIEW_AGAIN_CODES,
  type TransferImportPreview,
  type TransferStoredFile,
} from "@/components/data-transfer/transfer-import";
import { formatDate } from "@/lib/utils";
import { useScheduleImport } from "@/modules/logic/scheduler/hooks/use-schedule-transfer";
import { organizationNotFound } from "@/modules/logic/scheduler/utils/schedule-diff";
import {
  changedFields,
  fieldText,
  rowErrors,
  scheduleBlockedText,
  scheduleTransferErrorText,
  scheduleWarningText,
  type FieldDrafts,
} from "@/modules/logic/scheduler/utils/schedule-transfer";
import type { ScheduleTransferItem } from "@/modules/logic/scheduler/types/schedule.service.type";
import { ScheduleFileDiff, type DiffView } from "./schedule-file-diff";

const LOGIC_SCHEDULER_MODULE = "logic.scheduler";

type Envelope = TransferImportPreview<ScheduleTransferItem>;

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

type DetailProps = Readonly<{
  row: PreviewRow;
  item: ScheduleTransferItem | undefined;
  envelope: Envelope;
  action: ImportAction;
  drafts: FieldDrafts;
  errors: FieldDrafts;
  disabled: boolean;
  onActionChange: (action: ImportAction) => void;
  onFieldChange: (field: string, value: string | undefined) => void;
}>;

const VIEWS: { value: DiffView; label: string }[] = [
  { value: "split", label: "SCHEDULE_TRANSFER.DIFF_SPLIT" },
  { value: "unified", label: "SCHEDULE_TRANSFER.DIFF_UNIFIED" },
];

/** The selected schedule: its action, and the schedule as a file diff whose values can be set for this project. */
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
  const [view, setView] = useState<DiffView>("split");
  const [editing, setEditing] = useState<string | null>(null);
  const blocked = row.status === "blocked";
  const matched = row.status === "changed" || row.status === "same";
  const writes = action !== "skip";
  const name = row.name ?? "";
  const secrets = row.requires.filter((need) => need.kind === "secret").map((need) => need.name);
  const orgField = organizationNotFound(row, drafts);
  const warnings = row.warnings.filter(
    (warning) =>
      warning.field !== "organizationId" &&
      !(warning.code === "SAME_NAME_EXISTS" && action === "update"),
  );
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
        {row.status === "changed" && action !== "copy" ? (
          <div
            role="group"
            aria-label={t("SCHEDULE_TRANSFER.DIFF_VIEW")}
            className="ms-auto flex gap-0.5 rounded-md bg-muted p-0.5"
          >
            {VIEWS.map((option) => (
              <button
                key={option.value}
                type="button"
                aria-pressed={view === option.value}
                onClick={() => setView(option.value)}
                className={
                  view === option.value
                    ? "h-7 rounded-sm bg-background px-2.5 text-xs font-medium shadow-sm"
                    : "h-7 rounded-sm px-2.5 text-xs font-medium text-medium-emphasis"
                }
              >
                {t(option.label)}
              </button>
            ))}
          </div>
        ) : null}
      </div>
      <div className="flex min-h-0 flex-1 flex-col gap-3 overflow-y-auto bg-muted/30 px-5 py-4">
        {blocked ? <p className="text-sm">{scheduleBlockedText(row.reasonCode)}</p> : null}
        {!blocked && writes && orgField ? (
          <div className="flex items-center gap-2.5 rounded-lg border border-error/30 bg-error/5 px-3 py-2">
            <i aria-hidden="true" className="block h-2 w-2 shrink-0 rounded-full bg-error" />
            <span className="flex-1 text-sm">
              {t("SCHEDULE_TRANSFER.DIFF_ORG_BAR", { value: fieldText(orgField) })}
            </span>
            <Button
              type="button"
              size="xs"
              variant="destructive"
              disabled={disabled}
              onClick={() => setEditing("organizationId")}
            >
              {t("SCHEDULE_TRANSFER.CHOOSE_ORGANIZATION")}
            </Button>
          </div>
        ) : null}
        {!blocked && writes && warnings.length ? (
          <ul className="flex flex-col gap-1">
            {warnings.map((warning, index) => (
              <WarningLine
                key={`${warning.code}-${warning.field ?? ""}-${index}`}
                warning={warning}
              />
            ))}
          </ul>
        ) : null}
        {!blocked && writes && secrets.length ? (
          <p className="break-words text-xs">
            {t("SCHEDULE_TRANSFER.NEEDS_SECRETS", { names: secrets.join(", ") })}
          </p>
        ) : null}
        <ScheduleFileDiff
          row={row}
          current={matched && action !== "copy" ? row.current : null}
          incoming={row.incoming ?? item}
          drafts={drafts}
          errors={errors}
          view={view}
          editable={!blocked && writes && !disabled}
          editing={editing}
          onEditingChange={setEditing}
          onFieldChange={onFieldChange}
        />
        {!blocked && writes ? (
          <ul className="flex flex-col gap-0.5 text-xs text-medium-emphasis">
            {notes.map((note) => (
              <li key={note}>{note}</li>
            ))}
          </ul>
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
  const [stored, setStored] = useState<TransferStoredFile | null>(null);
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
    setStored(null);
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

  const show = (answer: Envelope) => {
    setEnvelope(answer);
    setPreview(answer);
    setActions(Object.fromEntries(answer.rows.map((row) => [row.key, defaultImportAction(row)])));
    setSelectedKey(answer.rows[0]?.key ?? null);
    setDrafts({});
  };

  /** Previews the stored file again: after a retry, or when apply answered that something changed since. */
  const runPreview = async (file: TransferStoredFile, mine = ticket.current) => {
    setPreviewError(null);
    try {
      const answer = await previewMutation.mutateAsync(file);
      if (mine === ticket.current) show(answer);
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
    let next: TransferStoredFile;
    try {
      next = await read.mutateAsync(chosen);
    } catch (error) {
      if (mine !== ticket.current) return;
      setPicked(null);
      setReadError(scheduleTransferErrorText(error));
      return;
    }
    if (mine !== ticket.current) return;
    setStored(next);
    await runPreview(next, mine);
  };

  const setDraft = (key: string, field: string, value: string | undefined) =>
    setDrafts((current) => {
      const next = { ...current[key] };
      if (value === undefined) delete next[field];
      else next[field] = value;
      return { ...current, [key]: next };
    });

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
        fileId: envelope.fileId,
        contentHash: envelope.contentHash,
        rows: choices,
      });
      close();
    } catch (error) {
      setApplyError(scheduleTransferErrorText(error));
      const code = transferErrorBody(error)?.code;
      if (code && TRANSFER_REVIEW_AGAIN_CODES.has(code))
        await runPreview({ fileId: envelope.fileId });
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
              <span className="flex min-w-0 items-center gap-1.5 rounded-md bg-muted px-2.5 py-1 text-xs text-medium-emphasis">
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
            {previewError && stored ? (
              <ErrorAlert>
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
