import { ArrowDownToLine, Loader2 } from "lucide-react";
import { useCallback, useEffect, useEffectEvent, useRef, useState } from "react";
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
  useCancelLanguageImportReview,
  useGetLanguageImportReview,
  useGetLanguageModules,
  useGetLanguages,
  useGetOpenLanguageImportReview,
  useImportLanguageFile,
  usePreviewLanguageImport,
} from "@/modules/localization/hooks/use-language-manager";
import { isErrorWithErrors } from "@/modules/localization/lib/error";
import type {
  IImportFile,
  ILanguageConfig,
  ILanguageImportPreviewRequest,
  ILanguageImportRequest,
  ILanguageImportReview,
  ILanguageImportReviewState,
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
import { ImportKeysAnalysing, ImportKeysLoadingOpenReview } from "./import-keys-analysing";
import { ImportKeysDoneStep, type ImportKeysOutcome } from "./import-keys-done-step";
import {
  importKeysErrorText,
  isStorageSizeRefusal,
  placementOf,
  readImportKeysError,
  readReviewFailure,
  readXlfFieldError,
  storageLimitErrorText,
  type ImportKeysError,
} from "./import-keys-errors";
import { ImportKeysFileStep, type TemplateFormat } from "./import-keys-file-step";
import { IMPORT_FIELD_FOCUS_CLASS, ImportKeysReviewStep } from "./import-keys-review-step";
import { parseImportReviewNotification } from "./import-review-notification";
import { useImportKeysFileLimit } from "./use-import-keys-file-limit";
import { useImportKeysReview } from "./use-import-keys-review";
import {
  EMPTY_XLF_SETTINGS,
  isXlfModuleNameTooLong,
  type XlfFieldErrors,
  type XlfSettingsValue,
} from "./import-keys-xlf-settings";
import {
  detectXlfLanguage,
  isValidXlfModuleName,
  isXlfFileName,
  XLF_NEW_MODULE,
} from "./xlf-import";

const MODULE = "localization.tools";

const TEMPLATE_URLS: Record<TemplateFormat, string> = {
  xlsx: "https://az-cdn.selise.biz/selisecdn/cdn/blocks-cloud/localization_xlsx.xlsx",
  csv: "https://az-cdn.selise.biz/selisecdn/cdn/blocks-cloud/localization_csv.csv",
  json: "https://az-cdn.selise.biz/selisecdn/cdn/blocks-cloud/localization_json.json",
};

/** One width for every step, so the dialog, stepper and footer do not jump; enough for the review rows. */
export const IMPORT_KEYS_DIALOG_WIDTH = "w-[min(96vw,760px)] max-w-none";

type Step = 0 | 1 | 2;
type InlineError = { message: string; details: string[] };

/** How often the dialog reads the status of a review being analysed (#305 §6.1 `StatusPollInterval`). */
export const IMPORT_REVIEW_POLL_INTERVAL_MS = 3000;

/** A review with the review screen's fields; a review answered before #305 has no status (A6). */
const isReadyReview = (
  review: ILanguageImportReviewState | null,
): review is ILanguageImportReviewState & ILanguageImportReview =>
  !!review && (review.status ?? "ready") === "ready" && !!review.summary;

/** One empty list while the project's languages load, so the detection effect does not run on every render. */
const NO_LANGUAGES: ILanguageConfig[] = [];

/** The XLF settings a review was started with, to show and reuse them (spec #416 H16, C18); null for others. */
const xlfSettingsOf = (review: ILanguageImportReviewState): XlfSettingsValue | null => {
  if (!review.xlfLanguage) return null;
  let module: string | null = review.xlfModuleId ?? null;
  if (!module && review.xlfNewModuleName) module = XLF_NEW_MODULE;
  return { language: review.xlfLanguage, module, newModuleName: review.xlfNewModuleName ?? "" };
};

/** Whether the XLF settings let the file be reviewed: a language and a module, or a valid new name. */
const isXlfComplete = (settings: XlfSettingsValue): boolean => {
  if (!settings.language || !settings.module) return false;
  return settings.module !== XLF_NEW_MODULE || isValidXlfModuleName(settings.newModuleName);
};

/** The preview body: the XLF settings only for an `.xlf` with complete settings (spec #416 §6.1, C16). */
const previewRequest = (
  fileId: string,
  settings: XlfSettingsValue | null,
): ILanguageImportPreviewRequest => {
  if (!settings?.language || !settings.module) return { fileId };
  return settings.module === XLF_NEW_MODULE
    ? { fileId, xlfLanguage: settings.language, xlfNewModuleName: settings.newModuleName.trim() }
    : { fileId, xlfLanguage: settings.language, xlfModuleId: settings.module };
};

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
  /** A review the worker analyses now; the page tells when it ends while the dialog is closed (#305). */
  onReviewStarted?: (reviewId: string, fileName: string) => void;
  /** The tenant's modules, so the review shows each module in its language-table colour. */
  languageModules?: readonly IModuleGets[];
}

/**
 * "Import keys" in three steps, like the Data, Function and Proxy imports: choose one file, review what
 * it would add, change or skip (the server is the only content validator and writes nothing), then
 * import and see the result from the completion notification. A review that went stale is run again.
 *
 * The worker analyses the file in the background (#305): Step 2 waits ("Analysing file…") and reads the
 * review's status every 3 s, and at once on the review's notification. The dialog can be closed and
 * reopened meanwhile: on open it shows the caller's newest open review.
 */
export default function ImportKeysDialog({
  dialogTitle,
  projectKey,
  onClose,
  onImportStarted,
  onImportRequestFailed,
  onReviewStarted,
  languageModules,
}: Readonly<IImportKeysDialogProps>) {
  const { t } = useT(MODULE);
  const { t: tShared } = useSharedT(IMPORT_REVIEW_MODULE);
  const [step, setStep] = useState<Step>(0);
  const [files, setFiles] = useState<File[] | null>(null);
  const [selectedFormat, setSelectedFormat] = useState<TemplateFormat>("json");
  const [fileError, setFileError] = useState<InlineError | null>(null);
  const [reviewError, setReviewError] = useState<InlineError | null>(null);
  const [review, setReview] = useState<ILanguageImportReviewState | null>(null);
  const [outcome, setOutcome] = useState<ImportKeysOutcome | null>(null);
  const [isChecking, setIsChecking] = useState(false);
  const [isRefreshing, setIsRefreshing] = useState(false);
  const [isApplying, setIsApplying] = useState(false);
  const [isLoadingOpenReview, setIsLoadingOpenReview] = useState(true);
  // Set by the review's notification: read its status now instead of at the next poll (#305 §6.9).
  const [statusNudge, setStatusNudge] = useState<{ reviewId: string; count: number } | null>(null);
  // The chosen `.xlf`'s language and module (spec #416 §4); null for any other file.
  const [xlfSettings, setXlfSettings] = useState<XlfSettingsValue | null>(null);
  const [xlfErrors, setXlfErrors] = useState<XlfFieldErrors>({});
  const limit = useImportKeysFileLimit();
  const { data: projectLanguages } = useGetLanguages();
  const { data: projectModules } = useGetLanguageModules();
  const xlfLanguages = projectLanguages ?? NO_LANGUAGES;
  const xlfModules = projectModules ?? languageModules ?? [];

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
  // The review on screen; a status answer for another review is dropped.
  const shownReviewId = useRef<string | null>(null);
  // The review whose status is being read, and whether to read it again when that answer is in.
  const statusInFlight = useRef<string | null>(null);
  const statusAgain = useRef(false);

  const { mutateAsync: getPresignedUrl } = useGetPreSignedUrlForUpload();
  const { mutateAsync: uploadFileMutate } = useUploadFile();
  const { mutateAsync: completeUploadMutate } = useCompleteUpload();
  const { mutateAsync: previewImport } = usePreviewLanguageImport();
  const { mutateAsync: importLanguageFile } = useImportLanguageFile();
  const { mutateAsync: getReviewStatus } = useGetLanguageImportReview();
  const { mutateAsync: getOpenReview } = useGetOpenLanguageImportReview();
  const { mutateAsync: cancelReview } = useCancelLanguageImportReview();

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
    const reviewNotification = parseImportReviewNotification(data);
    if (reviewNotification) {
      // Only the review on screen is read again; other reviews' notifications change nothing (C14).
      const { reviewId } = reviewNotification;
      if (reviewId === shownReviewId.current) {
        setStatusNudge((previous) => ({ reviewId, count: (previous?.count ?? 0) + 1 }));
      }
      return;
    }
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

  const showReview = (next: ILanguageImportReviewState | null) => {
    shownReviewId.current = next?.reviewId ?? null;
    setReview(next);
  };

  /**
   * A failed analysis: back to the file step with its reason, the file still chosen (#305 §4 Failed).
   * A review opened without its file (reopened) shows the review's file name; Review then previews its
   * Storage file again without uploading (A14).
   */
  const showFailedReview = (failed: ILanguageImportReviewState) => {
    if (uploaded.current?.fileId !== failed.fileId) {
      const placeholder = new File([], failed.fileName);
      uploaded.current = { file: placeholder, fileId: failed.fileId };
      setFiles([placeholder]);
    }
    // The file step keeps the review's XLF settings with its reason (spec #416 C18).
    const settings = xlfSettingsOf(failed);
    if (settings) setXlfSettings(settings);
    setFileError(importKeysErrorText(readReviewFailure(failed)));
    setReviewError(null);
    showReview(null);
    setStep(0);
  };

  /** Shows a review in any status: `analysing` and `ready` on Step 2, `failed` on Step 1. */
  const showReviewState = (next: ILanguageImportReviewState) => {
    if (next.status === "failed") {
      showFailedReview(next);
      return;
    }
    const settings = xlfSettingsOf(next);
    if (settings) setXlfSettings(settings);
    showReview(next);
    setStep(1);
  };

  /** A review the worker now analyses: shown, and reported to the page for its notice. */
  const showStartedReview = (started: ILanguageImportReviewState, fileName: string) => {
    if (started.status === "analysing") {
      onReviewStarted?.(started.reviewId, started.fileName || fileName);
    }
    showReviewState(started);
  };

  /** Reads the status of the review being analysed; `ready` and `failed` replace the wait (H3). */
  const checkReview = async (reviewId: string) => {
    if (statusInFlight.current === reviewId) {
      statusAgain.current = true;
      return;
    }
    statusInFlight.current = reviewId;
    statusAgain.current = false;
    const mine = ticket.current;
    const current = () => mine === ticket.current && shownReviewId.current === reviewId;
    try {
      const answer = await getReviewStatus({ reviewId });
      if (!current() || answer.status === "analysing") return;
      showReviewState(answer);
    } catch (error) {
      if (!current()) return;
      // Cancelled or replaced elsewhere: back to the file step. Anything else: the next poll asks again.
      if (readImportKeysError(error, "page")?.code === "REVIEW_NOT_FOUND") {
        showReview(null);
        setStep(0);
        showErrorToast({ errors: t("IMPORT_KEYS_DIALOG.ERROR_REVIEW_NOT_FOUND") });
      }
    } finally {
      statusInFlight.current = null;
      if (statusAgain.current && current()) void checkReview(reviewId);
    }
  };
  const onStatusDue = useEffectEvent((reviewId: string) => {
    void checkReview(reviewId);
  });

  const analysingReviewId = step === 1 && review?.status === "analysing" ? review.reviewId : null;

  // Every 3 s while the review is analysed; stops on ready, failed, cancel and close (#305 §6.9).
  useEffect(() => {
    if (!analysingReviewId) return;
    const timer = window.setInterval(
      () => onStatusDue(analysingReviewId),
      IMPORT_REVIEW_POLL_INTERVAL_MS,
    );
    return () => window.clearInterval(timer);
  }, [analysingReviewId]);

  // The review's notification: read its status now.
  useEffect(() => {
    if (statusNudge) onStatusDue(statusNudge.reviewId);
  }, [statusNudge]);

  /** On open: the caller's newest open review, if any (#305 §4 Reopen, H4, H14). */
  const openLatestReview = useEffectEvent(() => {
    const mine = ticket.current;
    const opened = (open: ILanguageImportReviewState | null) => {
      if (mine !== ticket.current) return;
      setIsLoadingOpenReview(false);
      if (open?.reviewId) showStartedReview(open, open.fileName);
    };
    // None (404), or it could not be read: the empty file step, as before.
    getOpenReview().then(opened, () => opened(null));
  });
  useEffect(() => {
    openLatestReview();
  }, []);

  const handleFilesChange = (next: File[] | null) => {
    ticket.current += 1;
    busy.current = false;
    setIsChecking(false);
    const file = next?.[0];
    if (file && file.size > limit.maxBytes) {
      // Over the project's limit: say which limit, and keep nothing chosen (#305 §4 Step 1).
      setFiles(null);
      setFileError(
        limit.storageBound
          ? storageLimitErrorText(limit.storageBytes)
          : importKeysErrorText({ code: "FILE_TOO_LARGE", problems: [] }),
      );
      return;
    }
    setFiles(next);
    setFileError(null);
    setXlfErrors({});
    // An `.xlf` needs its language and module; any other file clears them (spec #416 C16).
    setXlfSettings(file && isXlfFileName(file.name) ? EMPTY_XLF_SETTINGS : null);
  };

  // The chosen `.xlf`'s language, found in the browser (spec #416 §6.4) once the project's languages are
  // in; it fills an empty Language only, so a choice the user made is kept.
  const chosenFile = files?.[0] ?? null;
  useEffect(() => {
    if (!chosenFile || !isXlfFileName(chosenFile.name) || xlfLanguages.length === 0) return;
    let live = true;
    void detectXlfLanguage(chosenFile, xlfLanguages).then((found) => {
      if (!live || !found) return;
      setXlfSettings((current) =>
        current && current.language === null
          ? { ...current, language: found.languageCode }
          : current,
      );
    });
    return () => {
      live = false;
    };
  }, [chosenFile, xlfLanguages]);

  const handleXlfChange = (next: XlfSettingsValue) => {
    setXlfSettings(next);
    setXlfErrors({});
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

  const runPreview = async (fileId: string, settings: XlfSettingsValue | null) => {
    const answer = await previewImport(previewRequest(fileId, settings));
    if (!answer?.reviewId) throw answer?.errors ? { status: 400, errors: answer.errors } : answer;
    return answer;
  };

  /** The file's id in Storage: uploaded once per chosen file; null when the dialog moved on meanwhile. */
  const uploadOnce = async (file: File, mine: number) => {
    if (uploaded.current?.file === file && uploaded.current.fileId) return uploaded.current.fileId;
    const fileId = await uploadFile(file);
    if (mine !== ticket.current) return null;
    uploaded.current = { file, fileId };
    return fileId;
  };

  /** A refused upload or preview: inline on the file step when it is about the file, else a toast. */
  const showReviewRefusal = (error: unknown) => {
    const xlfError = readXlfFieldError(error);
    if (xlfError) {
      // Inline on the XLF field it names (spec #416 §6.7); the file and the other choices are kept.
      setXlfErrors({ [xlfError.field]: xlfError.message });
      return;
    }
    if (isStorageSizeRefusal(error)) {
      setFileError(storageLimitErrorText(limit.storageBytes));
      return;
    }
    const failure = readImportKeysError(error, "preview");
    if (failure && placementOf(failure.code, "preview") === "file-inline") {
      setFileError(importKeysErrorText(failure));
    } else {
      showErrorToast({ errors: toastErrors(error) });
    }
  };

  /**
   * Step 1 -> 2: upload (once per file), then start the review. A refused file stays chosen, with the
   * reason inline. A file reviewed before (Back, Cancel, a failed analysis) is not uploaded again.
   */
  const handleReview = async () => {
    const file = files?.[0];
    if (!file || busy.current) return;
    busy.current = true;
    const mine = ticket.current;
    setFileError(null);
    setIsChecking(true);
    try {
      const fileId = await uploadOnce(file, mine);
      if (fileId === null) return;
      const answer = await runPreview(fileId, isXlfFileName(file.name) ? xlfSettings : null);
      if (mine !== ticket.current) return;
      setReviewError(null);
      showStartedReview(answer, file.name);
    } catch (error) {
      if (mine === ticket.current) showReviewRefusal(error);
    } finally {
      if (mine === ticket.current) {
        busy.current = false;
        setIsChecking(false);
      }
    }
  };

  /** Runs the review again for the same uploaded file, without uploading; it is analysed again (C4, C5). */
  const refreshReview = async () => {
    const fileId = review?.fileId ?? uploaded.current?.fileId;
    if (!fileId) return;
    const fileName = review?.fileName ?? uploaded.current?.file.name ?? "";
    // The same XLF settings again: the review's own, else the file step's (spec #416 §6.1).
    const settings =
      (review ? xlfSettingsOf(review) : null) ?? (isXlfFileName(fileName) ? xlfSettings : null);
    const mine = ticket.current;
    setIsRefreshing(true);
    try {
      const answer = await runPreview(fileId, settings);
      if (mine !== ticket.current) return;
      showStartedReview(answer, fileName);
    } catch (error) {
      if (mine !== ticket.current) return;
      const xlfError = readXlfFieldError(error);
      if (xlfError) {
        setXlfErrors({ [xlfError.field]: xlfError.message });
        showReview(null);
        setStep(0);
        return;
      }
      const failure = readImportKeysError(error, "preview");
      if (failure && placementOf(failure.code, "preview") === "file-inline") {
        // The file itself is now refused: back to the file step with the reason.
        setFileError(importKeysErrorText(failure));
        showReview(null);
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

  /** Cancel while analysing: the review is deleted; the file step keeps the file (#305 H5). */
  const handleCancelAnalysis = async () => {
    const cancelled = review;
    if (!cancelled) return;
    ticket.current += 1;
    busy.current = false;
    setIsRefreshing(false);
    showReview(null);
    setStep(0);
    try {
      await cancelReview({ reviewId: cancelled.reviewId });
    } catch (error) {
      // Already gone is what Cancel wants; anything else is said.
      if (readImportKeysError(error, "page")?.code !== "REVIEW_NOT_FOUND") {
        showErrorToast({ errors: toastErrors(error) });
      }
    }
  };

  const readyReview = isReadyReview(review) ? review : null;
  const isAnalysing = review?.status === "analysing";

  const list = useImportKeysReview(step === 1 ? readyReview : null, handleExpired);

  const importCount = readyReview
    ? readyReview.summary.newKeys + readyReview.summary.changedKeys
    : 0;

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

  /** Step 2 -> 3: imports the reviewed file with the ready review's id, hash and fingerprint (H7). */
  const handleImport = async () => {
    const review = readyReview;
    if (!review || importCount === 0 || busy.current) return;
    const fileId = review.fileId ?? uploaded.current?.fileId;
    const fileName = review.fileName || uploaded.current?.file.name || "";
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

      {step === 0 && isLoadingOpenReview && <ImportKeysLoadingOpenReview />}

      {step === 0 && !isLoadingOpenReview && (
        <ImportKeysFileStep
          files={files}
          onFilesChange={handleFilesChange}
          format={selectedFormat}
          error={fileError}
          disabled={isChecking}
          maxBytes={limit.maxBytes}
          xlf={
            xlfSettings
              ? {
                  value: xlfSettings,
                  onChange: handleXlfChange,
                  languages: xlfLanguages,
                  modules: xlfModules,
                  errors: xlfErrors,
                }
              : null
          }
        />
      )}

      {step === 1 && review && isAnalysing && <ImportKeysAnalysing fileName={review.fileName} />}

      {step === 1 && readyReview && (
        <ImportKeysReviewStep
          review={readyReview}
          list={list}
          error={reviewError}
          refreshing={isRefreshing}
          languageModules={languageModules}
          languages={xlfLanguages}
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
                disabled={
                  !files ||
                  files.length === 0 ||
                  isChecking ||
                  isLoadingOpenReview ||
                  (!!xlfSettings &&
                    (!isXlfComplete(xlfSettings) ||
                      isXlfModuleNameTooLong(xlfSettings.newModuleName)))
                }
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
        {step === 1 && isAnalysing && (
          // Back is hidden while analysing; closing the dialog keeps the review (#305 §4 Step 2, C17).
          <div className="ml-auto flex gap-2">
            <Button
              variant="ghost"
              size="sm"
              className={secondaryButton}
              onClick={handleCancelAnalysis}
              data-testid="import-cancel-analysis"
            >
              {t("IMPORT_KEYS_DIALOG.CANCEL_ANALYSIS")}
            </Button>
            <Button size="sm" disabled data-testid="import-keys-submit">
              {t("IMPORT_KEYS_DIALOG.IMPORT")}
            </Button>
          </div>
        )}
        {step === 1 && !isAnalysing && (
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
