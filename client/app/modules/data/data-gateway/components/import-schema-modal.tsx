import {
  FileInput,
  FileUploader,
  FileUploaderContent,
  FileUploaderItem,
} from "@/components/file-uploader/file-uploader";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import {
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { ImportSteps } from "@/components/import-review";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";
import { ModuleName } from "@/constants/modules.constants";
import {
  useImportSchemaFile,
  usePreviewSchemaImport,
} from "@/modules/data/data-gateway/hooks/use-configuration";
import {
  IImportFile,
  ISchemaImportNotificationPayload,
  ISchemaImportPreview,
} from "@/modules/data/data-gateway/models/schema-import-export-notification";
import { NotificationData } from "@/modules/data/data-gateway/models/deployment-notification";
import { parseSchemaImportNotification } from "@/modules/data/data-gateway/utils/schema-import-notification";
import { useNotificationListener } from "@/modules/data/hooks/use-notification-listener";
import { ImportDoneStep } from "@/modules/data/data-gateway/components/import-schema/import-done-step";
import { ImportReviewStep } from "@/modules/data/data-gateway/components/import-schema/import-review-step";
import {
  readSchemaImportError,
  schemaImportErrorText,
} from "@/modules/data/data-gateway/components/import-schema/import-errors";
import {
  carrySelection,
  defaultSelection,
  isSelectable,
  type Selection,
} from "@/modules/data/data-gateway/components/import-schema/selection";
import { showErrorToast } from "@/hooks/use-toast";
import { isErrorWithErrors } from "@/lib/error";
import {
  useCompleteUpload,
  useGetPreSignedUrlForUpload,
  useUploadFile,
} from "@/modules/data/storage/hooks/use-storage-file";
import { storageService } from "@/modules/data/storage/services/storage.service";
import { getRuntimeEnv } from "@/lib/runtime-env";
import {
  AlertTriangle,
  ArrowDownToLine,
  CloudUpload,
  Loader2,
  Paperclip,
  TriangleAlert,
} from "lucide-react";
import { useCallback, useEffect, useRef, useState } from "react";
import { v4 as uuidv4 } from "uuid";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { useT as useSharedT } from "@seliseblocks/genesis-os";

const FileSvgDraw = () => {
  const { t } = useT("data.gateway.schema");
  return (
    <>
      <div className="mb-3 h-8 w-8 text-border-medium-emphasis">
        <CloudUpload />
      </div>
      <div className="mb-1 text-sm text-high-emphasis">
        <span className="font-semibold text-primary">
          {t("IMPORT_SCHEMA_MODAL.CLICK_TO_UPLOAD")}
        </span>{" "}
        {t("IMPORT_SCHEMA_MODAL.OR_DRAG_AND_DROP")}
      </div>
      <div className="text-xs text-low-emphasis">
        {t("IMPORT_SCHEMA_MODAL.JSON_ONLY_MAXIMUM_FILE_5MB")}
      </div>
    </>
  );
};

interface IImportFilesModalProps {
  projectKey: string;
  onClose(): void;
}

type Step = 0 | 1 | 2;
type InlineError = { message: string; details: string[] };

// Preview failures shown inline on step 1 with the file kept (C5); anything else is the generic toast.
const FILE_ERRORS = new Set([
  "FILE_NOT_FOUND",
  "FILE_TOO_LARGE",
  "INVALID_FILE",
  "CONTENT_HASH_MISMATCH",
]);
const CONFLICT_ERRORS = new Set(["FILE_CHANGED", "SCHEMA_CHANGED_AFTER_PREVIEW"]);
const SELECTION_ERRORS = new Set(["SELECTION_INVALID", "DEPENDENCY_NOT_SELECTED"]);

/**
 * Schema import in three steps (story #88 D14): choose a file, review what each schema would change and
 * leave schemas out, then the result. The review is read-only on the server; Import sends the ticked
 * schemas with the fingerprints of the latest review, and a stale review is run again.
 */
export default function ImportSchemaModal({ projectKey, onClose }: IImportFilesModalProps) {
  const { t } = useT("data.gateway.schema");
  const { t: tShared } = useSharedT(IMPORT_REVIEW_MODULE);
  const [files, setFiles] = useState<File[] | null>(null);
  const [step, setStep] = useState<Step>(0);
  const [fileId, setFileId] = useState<string | null>(null);
  const [preview, setPreview] = useState<ISchemaImportPreview | null>(null);
  const [selection, setSelection] = useState<Selection>(new Set());
  const [fileError, setFileError] = useState<InlineError | null>(null);
  const [reviewError, setReviewError] = useState<InlineError | null>(null);
  const [result, setResult] = useState<ISchemaImportNotificationPayload | null>(null);
  const [isChecking, setIsChecking] = useState(false);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [isApplying, setIsApplying] = useState(false);
  // The correlation id of the import this dialog started; set before the request so no notification is missed.
  const correlationId = useRef<string | null>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const shownStep = useRef<Step>(0);

  const { mutateAsync: getPresignedUrl } = useGetPreSignedUrlForUpload();
  const { mutateAsync: uploadFileMutate } = useUploadFile();
  const { mutateAsync: completeUploadMutate } = useCompleteUpload();
  const { mutateAsync: importSchemaFile } = useImportSchemaFile({} as IImportFile);
  const { mutateAsync: previewSchemaImport } = usePreviewSchemaImport();

  // Focus follows the step (C13); the dialog itself places the first focus.
  useEffect(() => {
    if (shownStep.current === step) return;
    shownStep.current = step;
    headingRef.current?.focus();
  }, [step]);

  const handleImportNotification = useCallback((notificationData: NotificationData) => {
    if (!correlationId.current) return;
    let payload: ISchemaImportNotificationPayload | null;
    try {
      payload = parseSchemaImportNotification(notificationData);
    } catch {
      // The page's own listeners report an unreadable notification.
      return;
    }
    if (payload?.CorrelationId && payload.CorrelationId === correlationId.current)
      setResult(payload);
  }, []);
  useNotificationListener("schema-import", handleImportNotification);

  const downloadTemplate = async () => {
    try {
      const url = getRuntimeEnv("BLOCKS_DATA_IMPORT_SAMPLE_FILE");

      const filename = "SCHEMA_TEMPLATE.json";

      if (!url) throw new Error("No URL received");

      // Fetch as blob
      const response = await fetch(url);
      if (!response.ok) throw new Error("File fetch failed");
      const blob = await response.blob();

      // Create a temporary object URL
      const blobUrl = window.URL.createObjectURL(blob);

      // Trigger download
      const link = document.createElement("a");
      link.href = blobUrl;
      link.download = filename;
      document.body.appendChild(link);
      link.click();
      document.body.removeChild(link);

      // Cleanup
      window.URL.revokeObjectURL(blobUrl);
    } catch (err) {
      console.error(err);
      showErrorToast({ errors: t("IMPORT_SCHEMA_MODAL.FAILED_TO_DOWNLOAD_TEMPLATE") });
    }
  };

  const dropZoneConfig = {
    maxFiles: 1,
    maxSize: 1024 * 1024 * 5, // 5MB as mentioned in the UI
    multiple: false,
    accept: {
      "application/json": [".json"],
    },
  };

  /** Uploads the file to Storage as a Private file (the server reads it by its id), and returns its file id. */
  const uploadFile = async (file: File) => {
    const res = await getPresignedUrl({
      itemId: "",
      accessModifier: "Private",
      configurationName: "Default",
      name: file.name,
      projectKey,
      tags: "",
      metaData: "",
      parentDirectoryId: "",
      moduleName: ModuleName.DataGateway,
    });

    if (!res.isSuccess) {
      throw new Error("Failed to get pre-signed URL");
    }

    await uploadFileMutate({
      url: res.uploadUrl,
      file,
      headers: res.requiredHeaders,
    });

    if (res.uploadCompletionRequired) {
      const completion = await completeUploadMutate({
        fileId: res.fileId,
        fileVersionId: res.fileVersionId ?? "",
      });
      if (completion.verificationStatus !== "Verified") {
        throw new Error(completion.rejectionReason ?? "File failed verification");
      }
    }

    await storageService.file.getFileByFileId({
      itemId: res.fileId,
      projectKey,
    });
    return res.fileId;
  };

  const runPreview = async (id: string) => {
    const response = await previewSchemaImport({ fileId: id });
    if (!response?.data) throw new Error("Empty import review");
    return response.data;
  };

  const showGenericError = (error: unknown) => {
    if (isErrorWithErrors(error)) {
      showErrorToast({ errors: error.errors });
    } else {
      showErrorToast({ errors: t("IMPORT_SCHEMA_MODAL.SOMETHING_WENT_WRONG_DURING_UPLOAD") });
    }
  };

  /** Step 1 -> 2: upload, then review. A file the server refuses stays chosen, with the reason inline. */
  const handleReview = async () => {
    const file = files?.[0];
    if (!file) return;
    setFileError(null);
    setIsChecking(true);
    try {
      const id = await uploadFile(file);
      const review = await runPreview(id);
      setFileId(id);
      setPreview(review);
      setSelection(defaultSelection(review.rows));
      setReviewError(null);
      setStep(1);
    } catch (error) {
      console.error("Error reviewing schema import:", file.name, error);
      const failure = readSchemaImportError(error, "preview");
      if (failure && FILE_ERRORS.has(failure.code)) setFileError(schemaImportErrorText(failure));
      else showGenericError(error);
    } finally {
      setIsChecking(false);
    }
  };

  /** Runs the review again for the same file, keeping ticks where the rows are still selectable. */
  const refreshReview = async () => {
    if (!fileId || !preview) return;
    setIsRefreshing(true);
    try {
      const review = await runPreview(fileId);
      setSelection(carrySelection(preview.rows, selection, review.rows));
      setPreview(review);
    } catch (error) {
      const failure = readSchemaImportError(error, "preview");
      if (failure && FILE_ERRORS.has(failure.code)) setReviewError(schemaImportErrorText(failure));
      else showGenericError(error);
    } finally {
      setIsRefreshing(false);
    }
  };

  /** Step 2 -> 3: sends the ticked schemas with the latest fingerprints. */
  const handleImport = async () => {
    if (!preview || !fileId || isApplying) return;
    const items = preview.rows
      .filter((row) => isSelectable(row) && selection.has(row.schemaName))
      .map((row) => ({ schemaName: row.schemaName, expectedFingerprint: row.currentFingerprint }));
    if (items.length === 0) return;
    const messageCoRelationId = uuidv4();
    correlationId.current = messageCoRelationId;
    setReviewError(null);
    setIsApplying(true);
    try {
      await importSchemaFile({
        messageCoRelationId,
        fileId,
        projectKey,
        contentHash: preview.contentHash,
        items,
      });
      setStep(2);
    } catch (error) {
      correlationId.current = null;
      const failure = readSchemaImportError(
        error,
        "apply",
        preview.rows.map((row) => row.schemaName),
      );
      if (failure && CONFLICT_ERRORS.has(failure.code)) {
        showErrorToast({ errors: t("IMPORT_SCHEMA_MODAL.SCHEMAS_CHANGED_AFTER_REVIEW") });
        await refreshReview();
      } else if (failure && SELECTION_ERRORS.has(failure.code)) {
        setReviewError(schemaImportErrorText(failure));
        await refreshReview();
      } else if (failure && FILE_ERRORS.has(failure.code)) {
        // The file went away or changed in Storage after the review: say why, above the list.
        setReviewError(schemaImportErrorText(failure));
      } else {
        showGenericError(error);
      }
    } finally {
      setIsApplying(false);
    }
  };

  const handleBack = () => {
    setReviewError(null);
    setStep(0);
  };

  const selectedCount = preview
    ? preview.rows.filter((row) => isSelectable(row) && selection.has(row.schemaName)).length
    : 0;
  const stepTitles = [
    tShared("IMPORT_STEPS.CHOOSE_FILE"),
    tShared("IMPORT_STEPS.REVIEW_CHANGES"),
    t("common:DONE"),
  ];

  return (
    <DialogContent
      className={cn(
        "flex max-h-[90vh] flex-col rounded-sm border border-border/40",
        // Review changes is as wide as the Function and Proxy import reviews; the other steps keep 640px.
        step === 1 ? "w-[min(96vw,1100px)] max-w-none" : "sm:max-w-[640px]",
      )}
    >
      <DialogHeader>
        <DialogTitle className="flex items-center gap-2 text-sm font-semibold text-foreground">
          <CloudUpload className="h-4 w-4 text-indigo-400" />
          {t("IMPORT_SCHEMA_MODAL.IMPORT")}
        </DialogTitle>
        <DialogDescription className="text-xs text-muted-foreground/60">
          {t("IMPORT_SCHEMA_MODAL.IMPORT_SCHEMA_FROM_A_FILE")}
        </DialogDescription>
      </DialogHeader>

      <ImportSteps current={step} />
      <h3 ref={headingRef} tabIndex={-1} className="sr-only" data-testid="import-step-heading">
        {stepTitles[step]}
      </h3>

      {step === 0 && (
        <>
          {/* Warning card — same readable warning tokens as the rest of the app
              (see AccessEffectLine's "none" tier, and the accordion's own
              last-rule-set warning), not the raw amber palette at low opacity,
              which read as barely-visible pale text on a near-white card. */}
          <div className="flex flex-col gap-1.5 rounded-sm border border-warning-500/50 bg-warning-100 px-3 py-2.5">
            <div className="flex items-center gap-2">
              <TriangleAlert className="h-3.5 w-3.5 shrink-0 text-warning-800" />
              <p className="text-xs font-semibold text-warning-800">
                {t("IMPORT_SCHEMA_MODAL.JSON_FORMAT")}
              </p>
            </div>
            <p className="text-xs text-warning-800">
              {t("IMPORT_SCHEMA_MODAL.PLEASE_DOWNLOAD_THE_JSON_TEMPLATE_AND")}
            </p>
          </div>

          {/* File uploader */}
          <FileUploader
            value={files}
            onValueChange={setFiles}
            // No new file while the chosen one is being uploaded and reviewed.
            dropzoneOptions={{ ...dropZoneConfig, disabled: isChecking }}
            className="relative my-1"
          >
            <FileInput className="rounded-sm border border-dashed border-border/30 bg-muted/5 hover:bg-muted/10 transition-colors">
              <div className="flex w-full flex-col items-center justify-center py-5">
                <FileSvgDraw />
              </div>
            </FileInput>
            <FileUploaderContent>
              {files &&
                files.length > 0 &&
                files.map((file, i) => (
                  <FileUploaderItem key={i} index={i}>
                    <Paperclip className="h-4 w-4 stroke-current" />
                    <span className="break-all">{file.name}</span>
                  </FileUploaderItem>
                ))}
            </FileUploaderContent>
          </FileUploader>

          {fileError && (
            <div
              role="alert"
              className="flex flex-col gap-1 rounded-sm border border-error/40 bg-error/5 px-3 py-2 text-xs text-error"
              data-testid="import-file-error"
            >
              <div className="flex items-start gap-2">
                <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
                <p className="break-words">{fileError.message}</p>
              </div>
              {fileError.details.length > 0 && (
                <ul className="list-disc space-y-0.5 pl-9">
                  {fileError.details.map((detail, index) => (
                    <li key={`${index}:${detail}`} className="break-words">
                      {detail}
                    </li>
                  ))}
                </ul>
              )}
            </div>
          )}
        </>
      )}

      {step === 1 && preview && (
        <ImportReviewStep
          rows={preview.rows}
          selection={selection}
          onSelectionChange={setSelection}
          error={reviewError}
          disabled={isApplying || isRefreshing}
        />
      )}

      {step === 2 && <ImportDoneStep result={result} />}

      <DialogFooter className="flex flex-wrap items-center justify-between gap-2">
        {step === 0 && (
          <>
            <button
              type="button"
              className="flex items-center gap-1.5 text-xs text-indigo-400/70 transition-colors hover:text-indigo-400"
              onClick={downloadTemplate}
            >
              <ArrowDownToLine className="h-3.5 w-3.5" />
              {t("IMPORT_SCHEMA_MODAL.TEMPLATE")}
            </button>
            <div className="flex gap-2">
              <Button
                variant="ghost"
                size="sm"
                className="border border-border/40 text-muted-foreground/70"
                onClick={onClose}
              >
                {t("common:CANCEL")}
              </Button>
              <Button
                size="sm"
                className="shadow-[0_0_12px_-2px_rgba(99,102,241,0.3)]"
                onClick={handleReview}
                disabled={!files || files.length === 0 || isChecking}
              >
                {isChecking && (
                  <Loader2 className="mr-1.5 h-4 w-4 animate-spin" aria-hidden="true" />
                )}
                {isChecking
                  ? t("IMPORT_SCHEMA_MODAL.CHECKING_FILE")
                  : tShared("IMPORT_STEPS.REVIEW_CHANGES")}
              </Button>
            </div>
          </>
        )}
        {step === 1 && (
          <>
            <Button
              variant="ghost"
              size="sm"
              className="border border-border/40"
              onClick={handleBack}
              disabled={isApplying}
            >
              {t("common:BACK")}
            </Button>
            <div className="flex gap-2">
              <Button
                variant="ghost"
                size="sm"
                className="border border-border/40 text-muted-foreground/70"
                onClick={onClose}
              >
                {t("common:CANCEL")}
              </Button>
              <Button
                size="sm"
                className="shadow-[0_0_12px_-2px_rgba(99,102,241,0.3)]"
                onClick={handleImport}
                disabled={selectedCount === 0 || isApplying || isRefreshing}
              >
                {(isApplying || isRefreshing) && (
                  <Loader2 className="mr-1.5 h-4 w-4 animate-spin" aria-hidden="true" />
                )}
                {t("IMPORT_SCHEMA_MODAL.IMPORT_SCHEMAS", { count: selectedCount })}
              </Button>
            </div>
          </>
        )}
        {step === 2 && (
          <Button size="sm" className="ml-auto" onClick={onClose}>
            {t("common:CLOSE")}
          </Button>
        )}
      </DialogFooter>
    </DialogContent>
  );
}
