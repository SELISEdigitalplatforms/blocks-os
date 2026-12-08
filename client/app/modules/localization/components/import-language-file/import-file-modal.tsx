import { ArrowDownToLine, Loader2 } from "lucide-react";
import { useCallback, useEffect, useRef, useState } from "react";
import { v4 as uuidv4 } from "uuid";
import { tStatic, useT } from "@seliseblocks/genesis-os/i18n";
import { useT as useSharedT } from "@seliseblocks/genesis-os";
import { ImportSteps } from "@/components/import-review";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";
import { Button } from "@/components/ui-kits/button/button";
import {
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
import { ModuleName } from "@/constants/modules.constants";
import { showErrorToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import {
  useImportLanguageFile,
  usePreviewLanguageImport,
} from "@/modules/localization/hooks/use-language-manager";
import { isErrorWithErrors } from "@/modules/localization/lib/error";
import type {
  IImportFile,
  ILanguageImportRequest,
  ILanguageImportReview,
  IModuleGets,
} from "@/modules/localization/models/language";
import { useNotificationListener } from "@/modules/localization/notification";
import { parseLanguageImportNotification } from "@/modules/localization/pages/language-table/hooks/use-language-import-progress";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/modules/localization/components/shared/tooltip/tooltip";
import {
  useCompleteUpload,
  useGetPreSignedUrlForUpload,
  useUploadFile,
} from "@blocks-storage/hooks/use-storage-file";
import { ImportKeysDoneStep, type ImportKeysOutcome } from "./import-keys-done-step";
import {
  importKeysErrorText,
  placementOf,
  readImportKeysError,
  type ImportKeysError,
} from "./import-keys-errors";
import { ImportKeysFileStep, type TemplateFormat } from "./import-keys-file-step";
import { IMPORT_FIELD_FOCUS_CLASS, ImportKeysReviewStep } from "./import-keys-review-step";
import { useImportKeysReview } from "./use-import-keys-review";

const MODULE = "localization.tools";

const TEMPLATE_URLS: Record<TemplateFormat, string> = {
  xlsx: "https://az-cdn.selise.biz/selisecdn/cdn/blocks-cloud/localization_xlsx.xlsx",
  csv: "https://az-cdn.selise.biz/selisecdn/cdn/blocks-cloud/localization_csv.csv",
  json: "https://az-cdn.selise.biz/selisecdn/cdn/blocks-cloud/localization_json.json",
};

/** The Review changes list needs the room (as in the Proxy import), so every step uses it. */
export const IMPORT_KEYS_DIALOG_WIDTH = "w-[min(96vw,1100px)] max-w-none";

type Step = 0 | 1 | 2;
type InlineError = { message: string; details: string[] };

/** The text of an upload or request failure for the generic error toast. */
const toastErrors = (error: unknown): unknown => {
  if (isErrorWithErrors(error)) {
    return Array.isArray(error.errors) ? error.errors.join(", ") : error.errors;
  }
  if (error instanceof Error && error.message) return error.message;
  if (typeof error === "string" && error) return error;
  return tStatic(MODULE, "IMPORT_KEYS_DIALOG.UNEXPECTED_ERROR");
};

export interface IImportKeysDialogProps {
  dialogTitle: string;
  projectKey: string;
  onClose?: () => void;
  onImportStarted?: (request: ILanguageImportRequest) => void;
  onImportRequestFailed?: (correlationId: string) => void;
  /** The tenant's modules, so the review shows each module in its language-table colour. */
  languageModules?: readonly IModuleGets[];
}

/**
 * "Import keys" in three steps, like the Data, Function and Proxy imports: choose one file, review what
 * it would add, change or skip (the server is the only content validator and writes nothing), then
 * import and see the result from the completion notification. A review that went stale is run again.
 */
export default function ImportKeysDialog({
  dialogTitle,
  projectKey,
  onClose,
  onImportStarted,
  onImportRequestFailed,
  languageModules,
}: Readonly<IImportKeysDialogProps>) {
  const { t } = useT(MODULE);
  const { t: tShared } = useSharedT(IMPORT_REVIEW_MODULE);
  const [step, setStep] = useState<Step>(0);
  const [files, setFiles] = useState<File[] | null>(null);
  const [selectedFormat, setSelectedFormat] = useState<TemplateFormat>("json");
  const [fileError, setFileError] = useState<InlineError | null>(null);
  const [reviewError, setReviewError] = useState<InlineError | null>(null);
  const [review, setReview] = useState<ILanguageImportReview | null>(null);
  const [outcome, setOutcome] = useState<ImportKeysOutcome | null>(null);
  const [isChecking, setIsChecking] = useState(false);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [isApplying, setIsApplying] = useState(false);

  // Bumped whenever the file changes or the dialog goes away: an answer for an older file is dropped (C10).
  const ticket = useRef(0);
  // The Storage file id of the file object it was uploaded from, so Back + Review does not upload again (H6).
  const uploaded = useRef<{ file: File; fileId: string } | null>(null);
  // Guards against a double click before the disabled state renders (C7).
  const busy = useRef(false);
  // The correlation id this dialog listens for; set before the request so no notification is missed.
  const correlationId = useRef<string | null>(null);
  // The first correlation id sent per review, for a REVIEW_ALREADY_APPLIED answer to a retried import.
  const appliedCorrelation = useRef<Map<string, string>>(new Map());
  const headingRef = useRef<HTMLHeadingElement>(null);
  const shownStep = useRef<Step>(0);

  const { mutateAsync: getPresignedUrl } = useGetPreSignedUrlForUpload();
  const { mutateAsync: uploadFileMutate } = useUploadFile();
  const { mutateAsync: completeUploadMutate } = useCompleteUpload();
  const { mutateAsync: previewImport } = usePreviewLanguageImport();
  const { mutateAsync: importLanguageFile } = useImportLanguageFile();

  // Focus follows the step (H2, C13); the dialog itself places the first focus.
  useEffect(() => {
    if (shownStep.current === step) return;
    shownStep.current = step;
    headingRef.current?.focus();
  }, [step]);

  useEffect(
    () => () => {
      ticket.current += 1;
    },
    [],
  );

  const handleNotification = useCallback((data: unknown) => {
    if (!correlationId.current) return;
    const notification = parseLanguageImportNotification(data);
    // Only this import's own notification ends the wait (C9).
    if (notification.correlationId !== correlationId.current) return;
    setOutcome({
      isSuccess: notification.isSuccess !== false,
      result: notification.result,
    });
  }, []);
  useNotificationListener("language-import-export", handleNotification);

  const handleFilesChange = (next: File[] | null) => {
    ticket.current += 1;
    busy.current = false;
    setIsChecking(false);
    setFiles(next);
    setFileError(null);
  };

  const downloadTemplate = async () => {
    try {
      const response = await fetch(TEMPLATE_URLS[selectedFormat]);
      if (!response.ok) throw new Error("File fetch failed");
      const blob = await response.blob();
      const blobUrl = window.URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = blobUrl;
      link.download = `Uilm_template.${selectedFormat}`;
      document.body.appendChild(link);
      link.click();
      document.body.removeChild(link);
      window.URL.revokeObjectURL(blobUrl);
    } catch (err) {
      console.error("Failed to download template:", err);
      showErrorToast({ errors: t("IMPORT_KEYS_DIALOG.TEMPLATE_DOWNLOAD_FAILED") });
    }
  };

  /** Uploads the file with the Storage sequence the dialog has always used, and returns its file id. */
  const uploadFile = async (file: File) => {
    const res = await getPresignedUrl({
      itemId: "",
      accessModifier: "Public",
      configurationName: "Default",
      name: file.name,
      projectKey,
      tags: "",
      metaData: "",
      parentDirectoryId: "",
      moduleName: ModuleName.Localization,
    });
    if (!res.isSuccess) {
      throw res.errors || new Error(t("IMPORT_KEYS_DIALOG.PRESIGNED_URL_FAILED"));
    }
    await uploadFileMutate({ url: res.uploadUrl, file });
    if (res.uploadCompletionRequired) {
      const completion = await completeUploadMutate({
        fileId: res.fileId,
        fileVersionId: res.fileVersionId ?? "",
      });
      if (completion.verificationStatus !== "Verified") {
        throw new Error(
          completion.rejectionReason ?? t("IMPORT_KEYS_DIALOG.FILE_VERIFICATION_FAILED"),
        );
      }
    }
    return res.fileId;
  };

  const runPreview = async (fileId: string) => {
    const answer = await previewImport({ fileId });
    if (!answer?.reviewId) throw answer?.errors ? { status: 400, errors: answer.errors } : answer;
    return answer;
  };

  /** Step 1 -> 2: upload (once per file), then review. A refused file stays chosen, with the reason inline. */
  const handleReview = async () => {
    const file = files?.[0];
    if (!file || busy.current) return;
    busy.current = true;
    const mine = ticket.current;
    setFileError(null);
    setIsChecking(true);
    try {
      let fileId = uploaded.current?.file === file ? uploaded.current.fileId : null;
      if (!fileId) {
        fileId = await uploadFile(file);
        if (mine !== ticket.current) return;
        uploaded.current = { file, fileId };
      }
      const answer = await runPreview(fileId);
      if (mine !== ticket.current) return;
      setReview(answer);
      setReviewError(null);
      setStep(1);
    } catch (error) {
      if (mine !== ticket.current) return;
      const failure = readImportKeysError(error, "preview");
      if (failure && placementOf(failure.code, "preview") === "file-inline") {
        setFileError(importKeysErrorText(failure));
      } else {
        showErrorToast({ errors: toastErrors(error) });
      }
    } finally {
      if (mine === ticket.current) {
        busy.current = false;
        setIsChecking(false);
      }
    }
  };

  /** Runs the review again for the same uploaded file, without uploading (C4, C5). */
  const refreshReview = async () => {
    const fileId = uploaded.current?.fileId;
    if (!fileId) return;
    const mine = ticket.current;
    setIsRefreshing(true);
    try {
      const answer = await runPreview(fileId);
      if (mine !== ticket.current) return;
      setReview(answer);
    } catch (error) {
      if (mine !== ticket.current) return;
      const failure = readImportKeysError(error, "preview");
      if (failure && placementOf(failure.code, "preview") === "file-inline") {
        // The file itself is now refused: back to the file step with the reason.
        setFileError(importKeysErrorText(failure));
        setReview(null);
        setStep(0);
      } else {
        showErrorToast({ errors: toastErrors(error) });
      }
    } finally {
      if (mine === ticket.current) setIsRefreshing(false);
    }
  };

  const handleExpired = () => {
    showErrorToast({ errors: t("IMPORT_KEYS_DIALOG.REVIEW_EXPIRED") });
    void refreshReview();
  };

  const list = useImportKeysReview(step === 1 ? review : null, handleExpired);

  const importCount = review ? review.summary.newKeys + review.summary.changedKeys : 0;

  let importButtonLabel = t("IMPORT_KEYS_DIALOG.IMPORT_N_KEYS", { count: importCount });
  if (isApplying) importButtonLabel = t("IMPORT_KEYS_DIALOG.IMPORTING");
  else if (importCount === 0) importButtonLabel = t("IMPORT_KEYS_DIALOG.NOTHING_TO_IMPORT");

  const applyFailed = async (failure: ImportKeysError | null, error: unknown) => {
    const placement = failure ? placementOf(failure.code, "apply") : null;
    if (!failure || !placement) {
      showErrorToast({ errors: toastErrors(error) });
      return;
    }
    switch (placement) {
      case "re-review":
        showErrorToast({ errors: t("IMPORT_KEYS_DIALOG.CHANGED_AFTER_REVIEW") });
        await refreshReview();
        return;
      case "expired":
        handleExpired();
        return;
      default:
        setReviewError(importKeysErrorText(failure));
    }
  };

  /** Step 2 -> 3: imports the reviewed file with the review's id, hash and fingerprint (H7). */
  const handleImport = async () => {
    if (!review || importCount === 0 || busy.current) return;
    const fileId = uploaded.current?.fileId;
    const fileName = uploaded.current?.file.name ?? review.fileName;
    if (!fileId) return;
    busy.current = true;
    const mine = ticket.current;
    const id = uuidv4();
    correlationId.current = id;
    if (!appliedCorrelation.current.has(review.reviewId)) {
      appliedCorrelation.current.set(review.reviewId, id);
    }
    setReviewError(null);
    setIsApplying(true);
    onImportStarted?.({ correlationId: id, fileName });
    const payload: IImportFile = {
      messageCoRelationId: id,
      fileId,
      projectKey,
      reviewId: review.reviewId,
      contentHash: review.contentHash,
      reviewFingerprint: review.reviewFingerprint,
    };
    try {
      await importLanguageFile(payload);
      if (mine !== ticket.current) return;
      setOutcome(null);
      setStep(2);
    } catch (error) {
      // The page stops tracking an import that never started (C15).
      onImportRequestFailed?.(id);
      if (mine !== ticket.current) return;
      const failure = readImportKeysError(error, "apply");
      if (failure?.code === "REVIEW_ALREADY_APPLIED") {
        // An earlier request for this review was queued (D3): wait for that import's notification.
        const earlier = appliedCorrelation.current.get(review.reviewId);
        if (earlier && earlier !== id) {
          correlationId.current = earlier;
          onImportStarted?.({ correlationId: earlier, fileName });
        } else {
          correlationId.current = null;
        }
        setOutcome(null);
        setStep(2);
        return;
      }
      correlationId.current = null;
      await applyFailed(failure, error);
    } finally {
      if (mine === ticket.current) {
        busy.current = false;
        setIsApplying(false);
      }
    }
  };

  const handleBack = () => {
    setReviewError(null);
    setStep(0);
  };

  const stepTitles = [
    tShared("IMPORT_STEPS.CHOOSE_FILE"),
    tShared("IMPORT_STEPS.REVIEW_CHANGES"),
    t("common:DONE"),
  ];

  const secondaryButton = "border border-border/40 text-muted-foreground/70";

  return (
    <DialogContent
      className={cn(
        "flex max-h-[90vh] flex-col rounded-sm border border-border/40",
        // One width for every step, so the dialog, stepper and footer do not jump between steps.
        IMPORT_KEYS_DIALOG_WIDTH,
      )}
      data-testid="import-keys-dialog"
    >
      <DialogHeader>
        <DialogTitle className="text-left text-sm font-semibold text-foreground">
          {dialogTitle}
        </DialogTitle>
        <DialogDescription className="text-left text-xs text-muted-foreground/60">
          {t("IMPORT_KEYS_DIALOG.DESCRIPTION")}
        </DialogDescription>
      </DialogHeader>

      <ImportSteps current={step} />
      <h3 ref={headingRef} tabIndex={-1} className="sr-only" data-testid="import-step-heading">
        {stepTitles[step]}
      </h3>

      {step === 0 && (
        <ImportKeysFileStep
          files={files}
          onFilesChange={handleFilesChange}
          format={selectedFormat}
          error={fileError}
          disabled={isChecking}
        />
      )}

      {step === 1 && review && (
        <ImportKeysReviewStep
          review={review}
          list={list}
          error={reviewError}
          refreshing={isRefreshing}
          languageModules={languageModules}
        />
      )}

      {step === 2 && <ImportKeysDoneStep outcome={outcome} />}

      <DialogFooter className="flex flex-wrap items-center justify-between gap-2 sm:justify-between">
        {step === 0 && (
          <>
            <div className="flex flex-row items-center gap-2">
              <Select
                value={selectedFormat}
                onValueChange={(value) => setSelectedFormat(value as TemplateFormat)}
              >
                <SelectTrigger
                  className={cn("h-8 w-[100px]", IMPORT_FIELD_FOCUS_CLASS)}
                  aria-label={t("IMPORT_KEYS_DIALOG.TEMPLATE_FORMAT")}
                  data-testid="import-template-format"
                >
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value="xlsx">XLSX</SelectItem>
                  <SelectItem value="csv">CSV</SelectItem>
                  <SelectItem value="json">JSON</SelectItem>
                </SelectContent>
              </Select>
              <TooltipProvider>
                <Tooltip>
                  <TooltipTrigger asChild>
                    <Button
                      size="icon"
                      variant="ghost"
                      className="text-primary"
                      onClick={downloadTemplate}
                      aria-label={t("IMPORT_KEYS_DIALOG.DOWNLOAD_TEMPLATE")}
                    >
                      <ArrowDownToLine className="h-4 w-4" />
                    </Button>
                  </TooltipTrigger>
                  <TooltipContent className="border-none bg-neutral-500 text-white shadow-none">
                    {t("IMPORT_KEYS_DIALOG.DOWNLOAD_TEMPLATE")}
                  </TooltipContent>
                </Tooltip>
              </TooltipProvider>
            </div>
            <div className="flex gap-2">
              <Button variant="ghost" size="sm" className={secondaryButton} onClick={onClose}>
                {t("common:CANCEL")}
              </Button>
              <Button
                size="sm"
                onClick={handleReview}
                disabled={!files || files.length === 0 || isChecking}
              >
                {isChecking && (
                  <Loader2 className="mr-1.5 h-4 w-4 animate-spin" aria-hidden="true" />
                )}
                {isChecking
                  ? t("IMPORT_KEYS_DIALOG.CHECKING_FILE")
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
              <Button variant="ghost" size="sm" className={secondaryButton} onClick={onClose}>
                {t("common:CANCEL")}
              </Button>
              <Button
                size="sm"
                onClick={handleImport}
                disabled={importCount === 0 || isApplying || isRefreshing}
                data-testid="import-keys-submit"
              >
                {(isApplying || isRefreshing) && (
                  <Loader2 className="mr-1.5 h-4 w-4 animate-spin" aria-hidden="true" />
                )}
                {importButtonLabel}
              </Button>
            </div>
          </>
        )}
        {step === 2 && (
          <>
            <Button size="sm" className="ml-auto" onClick={onClose}>
              {t("common:CLOSE")}
            </Button>
          </>
        )}
      </DialogFooter>
    </DialogContent>
  );
}
