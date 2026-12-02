import { useEffect, useRef, useState, type ReactNode } from "react";
import { Link, useNavigate } from "react-router";
import { v4 as uuidv4 } from "uuid";
import { Download, Loader2 } from "lucide-react";
import { useProjectStore, useScopedPath } from "@seliseblocks/genesis-os";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import {
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { ToastAction } from "@/components/ui-kits/toaster/toast";
import { toast } from "@/hooks/use-toast";
import {
  useGetLanguages,
  useSaveLanguageKeyUilmExport,
} from "@/modules/localization/hooks/use-language-manager";
import type { ExportOutputType, IKeyUilmExport } from "@/modules/localization/models/language";
import StepperWithoutIndicator from "@/modules/localization/components/shared/stepper/stepper-without-indicator";
import { dialogErrorText } from "@/modules/localization/components/export-tracker/export-error-text";
import { trackStartedExport } from "@/modules/localization/components/export-tracker/use-export-tracker-store";
import { ExportModuleStep } from "./export-module-step";
import { ExportLanguageStep } from "./export-language-step";
import { EXPORT_FORMATS, ExportFileStep, type ExportDateRange } from "./export-file-step";
import type { ExportScope } from "./export-selection-step";

const MODULE = "localization.tools";

const STEP_MODULES = 1;
const STEP_LANGUAGES = 2;
const STEP_FILE = 3;
const STEP_COUNT = 3;

const STEP_NAMES: Record<number, string> = {
  [STEP_MODULES]: "EXPORT_KEY.STEP_MODULES",
  [STEP_LANGUAGES]: "EXPORT_KEY.STEP_LANGUAGES",
  [STEP_FILE]: "EXPORT_KEY.STEP_FILE",
};

const startOfLocalDay = (date: Date) =>
  new Date(date.getFullYear(), date.getMonth(), date.getDate(), 0, 0, 0, 0);
const endOfLocalDay = (date: Date) =>
  new Date(date.getFullYear(), date.getMonth(), date.getDate(), 23, 59, 59, 999);

const compareText = (a: string, b: string) => a.localeCompare(b);

/**
 * The Key/UilmExport body (SPEC24 §6.1): no `appIds` for all modules, sorted ids for a selection; `languages: []`
 * for all languages; the date range as local start of the first day and local end of the last day (inclusive).
 */
export function buildExportPayload(choices: {
  outputType: ExportOutputType;
  correlationId: string;
  moduleScope: ExportScope;
  moduleIds: ReadonlySet<string>;
  languageScope: ExportScope;
  languages: ReadonlySet<string>;
  dateRange: ExportDateRange;
}): IKeyUilmExport {
  const payload: IKeyUilmExport = {
    outputType: choices.outputType,
    messageCoRelationId: choices.correlationId,
    languages: choices.languageScope === "selected" ? [...choices.languages].sort(compareText) : [],
  };
  if (choices.moduleScope === "selected") {
    payload.appIds = [...choices.moduleIds].sort(compareText);
  }
  const from = choices.dateRange?.from;
  if (from) {
    payload.startDate = startOfLocalDay(from).toISOString();
    payload.endDate = endOfLocalDay(choices.dateRange?.to ?? from).toISOString();
  }
  return payload;
}

interface ExportKeyProps {
  /** Kept for the existing mount; the dialog is mounted only while open, so every open starts from the defaults. */
  open?: boolean;
  onClose?: () => void;
}

/**
 * "Export keys": Modules, then Languages, then File (Data's "Export schema" layout). A started export is handed
 * to the export tracker, which reports it on any Localization page; a refused request is shown in step 3 with
 * the choices kept.
 */
export default function ExportKey({ onClose }: Readonly<ExportKeyProps>) {
  const { t } = useT(MODULE);
  const projectKey = useProjectStore()?.selectedProject?.tenantId || "";
  const navigate = useNavigate();
  const scoped = useScopedPath();

  const [currentStep, setCurrentStep] = useState(STEP_MODULES);
  const [moduleScope, setModuleScope] = useState<ExportScope>("all");
  const [moduleIds, setModuleIds] = useState<Set<string>>(() => new Set());
  const [languageScope, setLanguageScope] = useState<ExportScope>("all");
  const [languageCodes, setLanguageCodes] = useState<Set<string>>(() => new Set());
  const [outputType, setOutputType] = useState<ExportOutputType>(EXPORT_FORMATS[0].id);
  const [dateRange, setDateRange] = useState<ExportDateRange>(null);
  const [error, setError] = useState<ReactNode | null>(null);
  const [isPending, setIsPending] = useState(false);
  const submittingRef = useRef(false);

  const languagesQuery = useGetLanguages({ enabled: currentStep >= STEP_LANGUAGES });
  const { mutateAsync: exportAsync } = useSaveLanguageKeyUilmExport();

  /** Focus moves to the step heading when the step changes, not when the dialog opens. */
  const stepHeadingRef = useRef<HTMLHeadingElement>(null);
  const stepChangedRef = useRef(false);
  useEffect(() => {
    if (!stepChangedRef.current) return;
    stepChangedRef.current = false;
    stepHeadingRef.current?.focus();
  }, [currentStep]);

  const goToStep = (step: number) => {
    stepChangedRef.current = true;
    setError(null);
    setCurrentStep(step);
  };

  const languagesReady = Boolean(languagesQuery.data) && !languagesQuery.isError;
  const isNextDisabled =
    currentStep === STEP_MODULES
      ? moduleScope === "selected" && moduleIds.size === 0
      : !languagesReady || (languageScope === "selected" && languageCodes.size === 0);

  const openHistory = () => navigate(scoped("services/language/export-history"));

  const handleExport = async () => {
    // One request however often Export is pressed (C5).
    if (submittingRef.current) return;
    submittingRef.current = true;
    setIsPending(true);
    setError(null);

    const correlationId = uuidv4();
    const payload = buildExportPayload({
      outputType,
      correlationId,
      moduleScope,
      moduleIds,
      languageScope,
      languages: languageCodes,
      dateRange,
    });

    try {
      const response = await exportAsync(payload);
      if (!response?.isSuccess || !response.fileId) {
        setError(errorContent(response));
        return;
      }
      const fileName = response.fileName ?? "";
      // Tracked even when the dialog was closed while the request was pending (C17).
      trackStartedExport(projectKey, { fileId: response.fileId, fileName, correlationId });
      toast({
        title: t("EXPORT_KEY.EXPORT_STARTED_TITLE"),
        description: fileName || t("EXPORT_KEY.EXPORT_STARTED_DESCRIPTION"),
        variant: "info",
        action: (
          <ToastAction altText={t("EXPORT_TRACKER.EXPORT_HISTORY")} onClick={openHistory}>
            {t("EXPORT_TRACKER.EXPORT_HISTORY")}
          </ToastAction>
        ),
      });
      onClose?.();
    } catch (requestError) {
      setError(errorContent(requestError));
    } finally {
      submittingRef.current = false;
      setIsPending(false);
    }
  };

  /** The mapped text of a refused or failed request; NO_DEFAULT_LANGUAGE links to Configure. */
  function errorContent(source: unknown): ReactNode {
    const { code, text } = dialogErrorText(source);
    if (code !== "NO_DEFAULT_LANGUAGE") return text;
    return (
      <>
        {text}{" "}
        <Link to={scoped("services/configure")} className="underline">
          {t("EXPORT_KEY.OPEN_CONFIGURE")}
        </Link>
      </>
    );
  }

  return (
    <DialogContent className="flex max-h-[85vh] flex-col overflow-hidden rounded-sm border border-border/40 sm:max-w-[425px]">
      <DialogHeader>
        <DialogTitle className="flex items-center gap-2 text-left text-sm font-semibold text-foreground">
          <Download className="h-4 w-4" aria-hidden="true" />
          {t("EXPORT_KEY.TITLE")}
        </DialogTitle>
        <DialogDescription className="text-left text-xs text-muted-foreground/60">
          {t("EXPORT_KEY.DESCRIPTION")}
        </DialogDescription>
      </DialogHeader>

      <div className="flex-1 overflow-y-auto p-1 text-left">
        <h3
          ref={stepHeadingRef}
          tabIndex={-1}
          className="pb-2 text-sm font-medium text-foreground/80 outline-none"
        >
          {t("EXPORT_KEY.STEP_HEADING", {
            step: currentStep,
            total: STEP_COUNT,
            name: t(STEP_NAMES[currentStep]),
          })}
        </h3>

        <StepperWithoutIndicator currentStep={currentStep} stepNumber={STEP_MODULES}>
          <ExportModuleStep
            projectKey={projectKey}
            scope={moduleScope}
            onScopeChange={setModuleScope}
            selected={moduleIds}
            onSelectedChange={setModuleIds}
          />
        </StepperWithoutIndicator>

        <StepperWithoutIndicator currentStep={currentStep} stepNumber={STEP_LANGUAGES}>
          <ExportLanguageStep
            languages={languagesQuery.data}
            isLoading={languagesQuery.isPending}
            isError={languagesQuery.isError}
            onRetry={() => void languagesQuery.refetch()}
            scope={languageScope}
            onScopeChange={setLanguageScope}
            selected={languageCodes}
            onSelectedChange={setLanguageCodes}
          />
        </StepperWithoutIndicator>

        <StepperWithoutIndicator currentStep={currentStep} stepNumber={STEP_FILE}>
          <ExportFileStep
            outputType={outputType}
            onOutputTypeChange={setOutputType}
            dateRange={dateRange}
            onDateRangeChange={setDateRange}
            error={error}
          />
        </StepperWithoutIndicator>
      </div>

      <div className="mt-auto border-t border-border/40 pt-4">
        {currentStep === STEP_MODULES ? (
          <div className="flex flex-row-reverse gap-2">
            <Button size="sm" onClick={() => goToStep(STEP_LANGUAGES)} disabled={isNextDisabled}>
              {t("EXPORT_KEY.NEXT")}
            </Button>
            <DialogClose asChild>
              <Button variant="ghost" size="sm" className="border border-border/40">
                {t("common:CANCEL")}
              </Button>
            </DialogClose>
          </div>
        ) : (
          <div className="flex justify-between gap-2">
            <DialogClose asChild>
              <Button variant="ghost" size="sm" className="border border-border/40">
                {t("common:CANCEL")}
              </Button>
            </DialogClose>
            <div className="flex gap-2">
              <Button
                size="sm"
                variant="ghost"
                className="border border-border/40"
                onClick={() => goToStep(currentStep - 1)}
                disabled={isPending}
              >
                {t("common:BACK")}
              </Button>
              {currentStep === STEP_LANGUAGES ? (
                <Button size="sm" onClick={() => goToStep(STEP_FILE)} disabled={isNextDisabled}>
                  {t("EXPORT_KEY.NEXT")}
                </Button>
              ) : (
                <Button size="sm" onClick={() => void handleExport()} disabled={isPending}>
                  {isPending ? (
                    <>
                      <Loader2 className="mr-2 h-4 w-4 animate-spin" aria-hidden="true" />
                      {t("EXPORT_KEY.EXPORTING")}
                    </>
                  ) : (
                    t("EXPORT_KEY.EXPORT")
                  )}
                </Button>
              )}
            </div>
          </div>
        )}
      </div>
    </DialogContent>
  );
}
