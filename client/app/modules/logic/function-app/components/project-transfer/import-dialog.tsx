import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { emptyChoices } from "@/modules/logic/function-app/components/project-transfer/transfer-logic";
import { ImportSourceStep } from "@/modules/logic/function-app/components/project-transfer/import-source-step";
import { ImportReviewStep } from "@/modules/logic/function-app/components/project-transfer/import-review-step";
import { ImportDoneStep } from "@/modules/logic/function-app/components/project-transfer/import-done-step";
import type {
  IImportApplyResult,
  IImportPreview,
  IReviewChoices,
} from "@/modules/logic/function-app/components/project-transfer/transfer.types";

const STEPS = ["STEP_SOURCE", "STEP_REVIEW", "STEP_SAVED"] as const;

const Steps = ({ current }: Readonly<{ current: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <ol className="flex flex-wrap items-center gap-4 border-b pb-4">
      {STEPS.map((step, index) => (
        <li
          key={step}
          className={cn(
            "flex items-center gap-2 text-sm",
            index === current ? "font-semibold" : "text-medium-emphasis",
          )}
        >
          <span
            className={cn(
              "grid h-6 w-6 place-items-center rounded-full text-xs",
              index === current ? "bg-primary text-white" : "bg-muted",
            )}
          >
            {index + 1}
          </span>
          <span>{t(`TRANSFER.${step}`)}</span>
        </li>
      ))}
    </ol>
  );
};

/** Import (More ▾ › Move code): choose a source, review every change, saved as draft changes. */
export const ImportDialog = ({ onClose }: Readonly<{ onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: settings } = useFunctionAppSettings();
  const [preview, setPreview] = useState<IImportPreview | null>(null);
  const [choices, setChoices] = useState<IReviewChoices>(emptyChoices);
  const [result, setResult] = useState<IImportApplyResult | null>(null);
  const reviewing = !!preview && !result;
  const projectName = preview?.projectName ?? "";

  const startReview = (next: IImportPreview) => {
    setPreview(next);
    setChoices(emptyChoices());
  };

  const content = () => {
    if (preview && result)
      return <ImportDoneStep preview={preview} result={result} onClose={onClose} />;
    if (preview) {
      return (
        <ImportReviewStep
          preview={preview}
          choices={choices}
          onChoices={setChoices}
          onBack={() => setPreview(null)}
          onCancel={onClose}
          onDone={setResult}
        />
      );
    }
    return (
      <>
        <Steps current={0} />
        <ImportSourceStep onReview={startReview} onCancel={onClose} />
      </>
    );
  };

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent
        className={cn(
          "grid-cols-[minmax(0,1fr)]",
          reviewing
            ? "flex h-[92vh] max-w-[min(1400px,96vw)] flex-col gap-0 p-0"
            : "max-h-[92vh] max-w-2xl overflow-auto",
        )}
      >
        <DialogTitle className={cn((reviewing || !!result) && "sr-only")}>
          {result
            ? t("TRANSFER.DONE_TITLE")
            : t("TRANSFER.IMPORT_TITLE", { project: projectName || t("TRANSFER.THIS_PROJECT") })}
        </DialogTitle>
        <DialogDescription className="sr-only">
          {settings?.deployedCommitId ? t("TRANSFER.DONE_TEXT") : t("TRANSFER.NOTHING_LIVE")}
        </DialogDescription>
        {content()}
      </DialogContent>
    </Dialog>
  );
};
