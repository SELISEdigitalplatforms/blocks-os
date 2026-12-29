"use client";

import { useEffect, useId, useMemo, useRef, useState, type RefObject } from "react";
import { useDropzone, type FileRejection } from "react-dropzone";
import { useNavigate } from "react-router";
import { AlertTriangle, ArrowDownToLine, CloudUpload, Loader2, Paperclip } from "lucide-react";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { ToastAction } from "@/components/ui-kits/toaster/toast";
import { showErrorToast, toast } from "@/hooks/use-toast";
import { formatUiNumber } from "@/lib/ui-locale";
import { cn } from "@/lib/utils";
import type { DataImportResult } from "@/modules/data/data-gateway/models/data-import";
import { useStoragePath } from "@/modules/data/hooks/use-scoped-path";
import { useGetStorageConfigurations } from "@/modules/data/storage/hooks/use-storage-configuration";
import {
  useCompleteUpload,
  useGetPreSignedUrlForUpload,
  useUploadFile,
} from "@/modules/data/storage/hooks/use-storage-file";
import { storageService } from "@/modules/data/storage/services/storage.service";
import {
  checkImportFile,
  IMPORT_MAX_RECORDS,
  storageLimitOf,
} from "@/modules/data/data-gateway/components/schema-data/import-data/import-file-checks";
import {
  DATA_IMPORT_MODULE,
  firstFailureMessage,
  formatRecordError,
  importKey,
  isValidationFailure,
  jobFailureKey,
  startRefusalKey,
  uploadFailureKey,
} from "@/modules/data/data-gateway/components/schema-data/import-data/import-texts";
import {
  buildSampleFile,
  downloadSampleFile,
} from "@/modules/data/data-gateway/components/schema-data/import-data/sample-file";
import { uploadImportFile } from "@/modules/data/data-gateway/components/schema-data/import-data/upload-import-file";
import {
  useDataImportRun,
  type DataImportRun,
} from "@/modules/data/data-gateway/components/schema-data/import-data/use-data-import-run";

/** The most record errors a notification lists, and so the modal shows. */
const MAX_LISTED_ERRORS = 50;

type Phase = "idle" | "checking" | "uploading" | "starting";

const BUSY_KEYS: Record<Exclude<Phase, "idle">, string> = {
  checking: "CHECKING_FILE",
  uploading: "UPLOADING",
  starting: "STARTING",
};

const formatNumber = (value: number): string => formatUiNumber(value);

const projectKeyOf = (): string => useProjectStore.getState().selectedProject?.tenantId || "";

/** True when Storage can still read the file as the caller (Q1: tells SCHEMA_NOT_LIVE from FILE_NOT_FOUND). */
async function isFileReadable(fileId: string): Promise<boolean> {
  try {
    const file = await storageService.file.getFileByFileId({
      itemId: fileId,
      projectKey: projectKeyOf(),
    });
    return !!file?.itemId;
  } catch {
    return false;
  }
}

/** Opens Storage at the folder that holds the imported file, or says the file is gone (H11, C11). */
function useOpenImportedFile() {
  const { t } = useT(DATA_IMPORT_MODULE);
  const navigate = useNavigate();
  const storagePath = useStoragePath();
  return async (fileId: string) => {
    try {
      const file = await storageService.file.getFileByFileId({
        itemId: fileId,
        projectKey: projectKeyOf(),
      });
      if (!file?.itemId) throw new Error("not found");
      const folder = file.parentDirectoryID;
      void navigate(
        folder ? `${storagePath}?directoryId=${encodeURIComponent(folder)}` : storagePath,
      );
    } catch {
      showErrorToast({ errors: t(importKey("FILE_GONE")) });
    }
  };
}

interface FailureViewProps {
  failure: DataImportResult;
  onViewFile: () => void;
}

/** The last failure: the summary, up to 50 record errors and "+N more", and the link to the kept file (H9, H10). */
function FailureView({ failure, onViewFile }: Readonly<FailureViewProps>) {
  const { t } = useT(DATA_IMPORT_MODULE);
  const validation = isValidationFailure(failure);
  const listed = validation ? failure.errors.slice(0, MAX_LISTED_ERRORS) : [];
  const more = validation ? failure.totalErrorCount - listed.length : 0;
  const problems =
    failure.totalErrorCount === 1
      ? t(importKey("ONE_PROBLEM_FOUND"))
      : t(importKey("PROBLEMS_FOUND"), { count: formatNumber(failure.totalErrorCount) });

  return (
    <output
      className="flex min-h-0 flex-col gap-1.5 rounded-sm border border-error/40 bg-error/5 px-3 py-2 text-xs text-error"
      data-testid="data-import-failure"
    >
      <div className="flex items-start gap-2">
        <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
        <div className="flex flex-col gap-0.5">
          <p className="font-semibold break-words">
            {validation ? problems : t(importKey("NOTHING_IMPORTED"))}
          </p>
          {!validation && <p className="break-words">{t(jobFailureKey(failure.errorCode))}</p>}
        </div>
      </div>
      {listed.length > 0 && (
        <ul
          className="max-h-48 list-disc space-y-0.5 overflow-y-auto pl-9"
          data-testid="data-import-errors"
        >
          {listed.map((error, index) => (
            <li key={`${index}:${error.record}:${error.field}`} className="break-words">
              {formatRecordError(error, t, formatNumber)}
            </li>
          ))}
        </ul>
      )}
      {more > 0 && <p className="pl-5">{t(importKey("MORE"), { count: formatNumber(more) })}</p>}
      {failure.fileId && (
        <button
          type="button"
          className="self-start pl-5 text-xs text-indigo-400/70 underline-offset-2 transition-colors hover:text-indigo-400 hover:underline"
          onClick={onViewFile}
        >
          {t(importKey("VIEW_IMPORTED_FILE"))}
        </button>
      )}
    </output>
  );
}

interface ImportBodyProps {
  schemaName: string;
  rawIntrospection?: unknown;
  introspectionPending: boolean;
  hasUnpublishedChanges: boolean;
  referenceFieldPaths: ReadonlySet<string>;
  run: DataImportRun;
  onClose: () => void;
  onViewFile: (fileId: string) => void;
}

/**
 * The modal's content. It mounts with the open dialog and unmounts when it closes, so closing (Cancel, Escape, the
 * close button) clears the chosen file and stops the steps that are not sent yet (Q2); an endpoint call already sent
 * still enters the running state through the tab's import state.
 */
function ImportBody({
  schemaName,
  rawIntrospection,
  introspectionPending,
  hasUnpublishedChanges,
  referenceFieldPaths,
  run,
  onClose,
  onViewFile,
}: Readonly<ImportBodyProps>) {
  const { t } = useT(DATA_IMPORT_MODULE);
  const [file, setFile] = useState<File | null>(null);
  const [phase, setPhase] = useState<Phase>("idle");
  const [error, setError] = useState<string | null>(null);
  const attemptRef = useRef(0);
  const mountedRef = useRef(true);
  const sampleReasonId = useId();
  const storageReasonId = useId();

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // Read only once the modal is open, never by the Data tab itself (P-d).
  const storageConfigurations = useGetStorageConfigurations();
  const { mutateAsync: presign } = useGetPreSignedUrlForUpload();
  const { mutateAsync: put } = useUploadFile();
  const { mutateAsync: complete } = useCompleteUpload();

  const isRunning = run.running !== null;
  const isBusy = phase !== "idle";
  const isCheckingStorage = storageConfigurations.isLoading;
  const storageLimit = storageConfigurations.data
    ? storageLimitOf(storageConfigurations.data)
    : null;

  const sample = useMemo(
    () => buildSampleFile(rawIntrospection, introspectionPending, schemaName, referenceFieldPaths),
    [rawIntrospection, introspectionPending, schemaName, referenceFieldPaths],
  );
  let sampleReason: string | null = null;
  if (sample === "loading") sampleReason = t("RECORD_ROW_MENU.LOADING_PUBLISHED_SCHEMA");
  else if (sample === "unavailable") sampleReason = t(importKey("SAMPLE_UNAVAILABLE"));

  const chooseFile = (accepted: File[], rejected: FileRejection[]) => {
    if (accepted.length !== 1 || rejected.length > 0) {
      setError(t(importKey("CHECK_ONE_JSON_FILE")));
      return;
    }
    setFile(accepted[0]);
    setError(null);
    run.clearFailure();
  };

  const dropzone = useDropzone({
    accept: { "application/json": [".json"] },
    multiple: false,
    disabled: isBusy || isRunning,
    onDrop: chooseFile,
  });

  const handleImport = async () => {
    if (!file) return;
    attemptRef.current += 1;
    const attempt = attemptRef.current;
    const live = () => mountedRef.current && attemptRef.current === attempt;
    const stop = (text: string) => {
      setError(text);
      setPhase("idle");
    };

    setError(null);
    // A new import clears the previous failure view (C12), whichever step it stops at.
    run.clearFailure();
    setPhase("checking");
    const check = await checkImportFile(file, storageLimit);
    if (!live()) return;
    if (!check.ok) {
      const values = check.values
        ? { count: formatNumber(check.values.count), max: formatNumber(check.values.max) }
        : undefined;
      stop(t(importKey(check.key), values));
      return;
    }

    setPhase("uploading");
    const upload = await uploadImportFile(file, {
      projectKey: projectKeyOf(),
      presign,
      put,
      complete,
      shouldContinue: live,
    });
    if (!upload || !live()) return;
    if (!upload.ok) {
      stop(t(uploadFailureKey(upload.reason)));
      return;
    }

    setPhase("starting");
    const started = await run.start(upload.fileId);
    if (started.ok) {
      if (live()) setPhase("idle");
      return;
    }
    let refusal: Parameters<typeof startRefusalKey>[0] = started.refusal;
    if (refusal === "not-found") {
      refusal = (await isFileReadable(upload.fileId)) ? "schema-not-live" : "file-not-found";
    }
    if (live()) stop(t(startRefusalKey(refusal)));
  };

  const showFailure = !isRunning && !isBusy && run.failure !== null;
  const failure = run.failure;

  return (
    <>
      <DialogHeader>
        <DialogTitle className="flex items-center gap-2 text-sm font-semibold text-foreground">
          <CloudUpload className="h-4 w-4 text-indigo-400" aria-hidden="true" />
          {t(importKey("TITLE"), { schemaName })}
        </DialogTitle>
        <DialogDescription className="text-xs text-muted-foreground/60">
          {t(importKey("DESCRIPTION"))}
        </DialogDescription>
      </DialogHeader>

      <div
        className="flex flex-col gap-1 text-xs text-muted-foreground"
        data-testid="data-import-notes"
      >
        <p>{t(importKey("SAMPLE_NOTE"))}</p>
        {hasUnpublishedChanges && <p>{t(importKey("UNPUBLISHED_NOTE"))}</p>}
      </div>

      <div
        {...dropzone.getRootProps({
          role: "button",
          "aria-label": t(importKey("DROP_ZONE_LABEL")),
          "aria-disabled": isBusy || isRunning,
          className: cn(
            "flex w-full flex-col items-center justify-center rounded-sm border border-dashed border-border/30 bg-muted/5 py-5 transition-colors hover:bg-muted/10 focus:outline-hidden focus-visible:ring-2 focus-visible:ring-ring",
            isBusy || isRunning ? "cursor-not-allowed opacity-50" : "cursor-pointer",
          ),
        })}
        data-testid="data-import-drop-zone"
      >
        <input {...dropzone.getInputProps()} data-testid="data-import-file-input" />
        <CloudUpload className="mb-3 h-8 w-8 text-border-medium-emphasis" aria-hidden="true" />
        <p className="mb-1 text-sm text-high-emphasis">
          <span className="font-semibold text-primary">
            {t("IMPORT_SCHEMA_MODAL.CLICK_TO_UPLOAD")}
          </span>{" "}
          {t("IMPORT_SCHEMA_MODAL.OR_DRAG_AND_DROP")}
        </p>
        <p className="text-xs text-low-emphasis">
          {t(importKey("DROP_ZONE_HINT"), { max: formatNumber(IMPORT_MAX_RECORDS) })}
        </p>
      </div>
      {file && (
        <p
          className="flex items-center gap-1.5 px-1 text-xs font-medium"
          data-testid="data-import-chosen-file"
        >
          <Paperclip className="h-4 w-4 shrink-0 stroke-current" aria-hidden="true" />
          <span className="break-all">{file.name}</span>
        </p>
      )}

      {error && (
        <div
          role="alert"
          className="flex items-start gap-2 rounded-sm border border-error/40 bg-error/5 px-3 py-2 text-xs text-error"
          data-testid="data-import-error"
        >
          <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
          <p className="break-words">{error}</p>
        </div>
      )}

      {isRunning && (
        <div
          role="status"
          aria-live="polite"
          className="flex items-start gap-2 rounded-sm border border-border/40 px-3 py-2 text-xs text-muted-foreground"
          data-testid="data-import-running"
        >
          <Loader2 className="mt-0.5 h-3.5 w-3.5 shrink-0 animate-spin" aria-hidden="true" />
          <p>{t(importKey("RUNNING"))}</p>
        </div>
      )}

      {showFailure && failure && (
        <FailureView failure={failure} onViewFile={() => onViewFile(failure.fileId)} />
      )}

      <DialogFooter className="flex flex-wrap items-center justify-between gap-2 sm:justify-between">
        <div className="flex flex-wrap items-center gap-2">
          <button
            type="button"
            className="flex items-center gap-1.5 text-xs text-indigo-400/70 transition-colors hover:text-indigo-400 disabled:cursor-not-allowed disabled:opacity-50"
            disabled={sampleReason !== null}
            aria-describedby={sampleReason ? sampleReasonId : undefined}
            onClick={() => {
              if (typeof sample === "object") downloadSampleFile(sample);
            }}
          >
            <ArrowDownToLine className="h-3.5 w-3.5" aria-hidden="true" />
            {t(importKey("DOWNLOAD_SAMPLE"))}
          </button>
          {sampleReason && (
            <span id={sampleReasonId} className="text-xs text-muted-foreground">
              {sampleReason}
            </span>
          )}
        </div>
        <div className="flex flex-wrap items-center gap-2">
          {isCheckingStorage && (
            <span
              id={storageReasonId}
              className="flex items-center gap-1.5 text-xs text-muted-foreground"
            >
              <Loader2 className="h-3.5 w-3.5 animate-spin" aria-hidden="true" />
              {t(importKey("CHECKING_STORAGE_LIMIT"))}
            </span>
          )}
          <Button
            type="button"
            variant="ghost"
            size="sm"
            className="border border-border/40 text-muted-foreground/70"
            onClick={onClose}
            data-testid="data-import-cancel"
          >
            {isRunning ? t("common:CLOSE") : t("common:CANCEL")}
          </Button>
          <Button
            type="button"
            size="sm"
            className="shadow-[0_0_12px_-2px_rgba(99,102,241,0.3)]"
            onClick={() => void handleImport()}
            disabled={!file || isBusy || isRunning || isCheckingStorage}
            aria-describedby={isCheckingStorage ? storageReasonId : undefined}
            data-testid="data-import-submit"
          >
            {isBusy && <Loader2 className="mr-1.5 h-4 w-4 animate-spin" aria-hidden="true" />}
            {isBusy ? t(importKey(BUSY_KEYS[phase])) : t(importKey("IMPORT"))}
          </Button>
        </div>
      </DialogFooter>
    </>
  );
}

export interface DataImportPanelProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  schemaName: string;
  rawIntrospection?: unknown;
  introspectionPending: boolean;
  hasUnpublishedChanges: boolean;
  /** Paths (`Field` or `Dto.Field`) of fields with a Reference rule; the sample leaves them out. */
  referenceFieldPaths: ReadonlySet<string>;
  /** Told whenever an import starts or ends running, so the toolbar button can be disabled (C12). */
  onRunningChange: (running: boolean) => void;
  /** Reloads the Data tab's current page after a successful import (H8). */
  onImported: () => void;
  /** The toolbar button; focus returns there when the modal closes (C16). */
  returnFocusRef: RefObject<HTMLButtonElement | null>;
}

/**
 * The Data tab's import (#386): the modal and the import state that outlives it. Lazy-loaded by the tab on the first
 * click of "Import data" (P-c) and kept mounted with the tab from then on.
 */
export default function DataImportPanel({
  open,
  onOpenChange,
  schemaName,
  rawIntrospection,
  introspectionPending,
  hasUnpublishedChanges,
  referenceFieldPaths,
  onRunningChange,
  onImported,
  returnFocusRef,
}: Readonly<DataImportPanelProps>) {
  const { t } = useT(DATA_IMPORT_MODULE);
  const openImportedFile = useOpenImportedFile();

  const run = useDataImportRun({
    schemaName,
    onSuccess: (result) => {
      onOpenChange(false);
      const description =
        result.importedCount === 1
          ? t(importKey("ONE_RECORD_IMPORTED"))
          : t(importKey("RECORDS_IMPORTED"), { count: formatNumber(result.importedCount) });
      const viewFile = t(importKey("VIEW_IMPORTED_FILE"));
      toast({
        variant: "success",
        title: t("common:SUCCESS"),
        description,
        action: (
          <ToastAction altText={viewFile} onClick={() => void openImportedFile(result.fileId)}>
            {viewFile}
          </ToastAction>
        ),
      });
      onImported();
    },
    onFailure: (result) => {
      toast({
        variant: "destructive",
        title: t(importKey("FAILED_TITLE")),
        description: firstFailureMessage(result, t, formatNumber),
      });
    },
  });

  const isRunning = run.running !== null;
  useEffect(() => {
    onRunningChange(isRunning);
  }, [isRunning, onRunningChange]);

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent
        className="flex max-h-[90vh] flex-col rounded-sm border border-border/40 sm:max-w-[640px]"
        onCloseAutoFocus={(event) => {
          const button = returnFocusRef.current;
          if (button) {
            event.preventDefault();
            button.focus();
          }
        }}
      >
        <ImportBody
          schemaName={schemaName}
          rawIntrospection={rawIntrospection}
          introspectionPending={introspectionPending}
          hasUnpublishedChanges={hasUnpublishedChanges}
          referenceFieldPaths={referenceFieldPaths}
          run={run}
          onClose={() => onOpenChange(false)}
          onViewFile={(fileId) => void openImportedFile(fileId)}
        />
      </DialogContent>
    </Dialog>
  );
}
