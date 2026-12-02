import { useEffect } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { CheckCircle2, FileInput, Loader2, RotateCcw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { Progress } from "@/components/ui-kits/progress/progress";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { MigrateReport } from "@/modules/logic/function-app/components/migrate-dialog/migrate-report";
import { useMigrateFunctions } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

const ErrorBox = ({ message, onRetry }: Readonly<{ message: string; onRetry?: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div role="alert" className="flex flex-col items-start gap-2 rounded-md border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800">
      <span>{message}</span>
      {onRetry && (
        <Button size="sm" variant="outline" className="gap-1.5" onClick={onRetry}>
          <RotateCcw className="h-3.5 w-3.5" />
          <span>{t("common:RETRY")}</span>
        </Button>
      )}
    </div>
  );
};

/**
 * Import: a dry run shows what would be brought in (files, merged packages, version conflicts, warnings); "Import"
 * saves it as the first version of the workspace, with a progress bar while it runs and a result when it is done.
 * Nothing goes live until a deploy.
 */
export const MigrateDialog = ({ open, onOpenChange }: Readonly<{ open: boolean; onOpenChange: (open: boolean) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const dryRun = useMigrateFunctions();
  const apply = useMigrateFunctions();
  const { mutate: runDry, reset: resetDry } = dryRun;
  const { reset: resetApply } = apply;
  const imported = apply.data;

  useEffect(() => {
    if (open) {
      runDry({ dryRun: true });
    } else {
      resetDry();
      resetApply();
    }
  }, [open, runDry, resetDry, resetApply]);

  const importNow = () => apply.mutate({ dryRun: false });
  const report = dryRun.data;

  const content = () => {
    if (imported) {
      return (
        <div className="flex flex-col items-center gap-2 py-8 text-center">
          <CheckCircle2 className="h-10 w-10 text-success" aria-hidden="true" />
          <p className="text-base font-semibold">{t("OS_PAGES.IMPORT_DONE_TITLE", { count: imported.functions.length })}</p>
          <p className="text-sm text-medium-emphasis">{t("MIGRATE.DONE", { commit: shortId(imported.commitId) })}</p>
          <p className="text-xs text-medium-emphasis">{t("OS_PAGES.IMPORT_DONE_TEXT")}</p>
        </div>
      );
    }
    if (apply.isPending) {
      return (
        <div className="flex flex-col gap-3 py-8" aria-live="polite">
          <p className="text-sm font-medium">{t("OS_PAGES.IMPORTING")}</p>
          <Progress value={66} className="h-2" indicatorClassName="animate-pulse" aria-label={t("OS_PAGES.IMPORTING")} />
        </div>
      );
    }
    if (dryRun.isPending) {
      return (
        <p className="flex items-center gap-2 py-8 text-sm text-medium-emphasis">
          <Loader2 className="h-4 w-4 animate-spin" />
          <span>{t("MIGRATE.CHECKING")}</span>
        </p>
      );
    }
    if (dryRun.isError) return <ErrorBox message={errorInfo(dryRun.error).message ?? t("MIGRATE.DRY_RUN_FAILED")} onRetry={() => runDry({ dryRun: true })} />;
    return (
      <>
        {report && <MigrateReport report={report} />}
        {apply.isError && <ErrorBox message={errorInfo(apply.error).message ?? t("MIGRATE.FAILED")} />}
      </>
    );
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-2xl">
        <DialogHeader>
          <DialogTitle>{t("MIGRATE.TITLE")}</DialogTitle>
          <DialogDescription>{t("MIGRATE.DESCRIPTION")}</DialogDescription>
        </DialogHeader>

        {content()}

        <DialogFooter className="flex-wrap items-center gap-2 sm:justify-between">
          <p className="text-xs text-medium-emphasis">{imported ? "" : t("MIGRATE.KEEP_RUNNING")}</p>
          <div className="flex gap-2">
            {imported ? (
              <Button onClick={() => onOpenChange(false)}>{t("OS_PAGES.DONE")}</Button>
            ) : (
              <>
                <Button variant="outline" onClick={() => onOpenChange(false)} disabled={apply.isPending}>
                  {t("common:CANCEL")}
                </Button>
                <Button onClick={importNow} disabled={!report || report.functions.length === 0 || apply.isPending} className="gap-1.5">
                  {apply.isPending ? <Loader2 className="h-4 w-4 animate-spin" /> : <FileInput className="h-4 w-4" />}
                  <span>{t("MIGRATE.CREATE_COMMIT")}</span>
                </Button>
              </>
            )}
          </div>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
