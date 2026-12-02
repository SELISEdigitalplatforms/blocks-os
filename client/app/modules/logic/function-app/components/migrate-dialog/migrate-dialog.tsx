import { useEffect } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { AlertTriangle, ArrowRight, Loader2, PackageOpen, RotateCcw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui-kits/dialog/dialog";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { useMigrateFunctions } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import type { IMigrationReport } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";

const TS_NOCHECK = "@ts-nocheck";

const ReportBody = ({ report }: { report: IMigrationReport }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const packages = Object.entries(report.packages).sort(([a], [b]) => a.localeCompare(b));
  return (
    <div className="flex max-h-[60vh] flex-col gap-5 overflow-y-auto pr-1">
      <section className="flex flex-col gap-2">
        <p className="text-sm font-semibold">{t("MIGRATE.CONVERTED", { count: report.functions.length })}</p>
        {report.functions.length === 0 && <p className="text-xs text-medium-emphasis">{t("MIGRATE.NO_FUNCTIONS")}</p>}
        <ul className="flex flex-col divide-y rounded-md border">
          {report.functions.map((fn) => {
            const noCheck = fn.warnings.some((warning) => warning.includes(TS_NOCHECK));
            return (
              <li key={fn.oldId} className="flex flex-col gap-1 px-3 py-2 text-xs">
                <div className="flex flex-wrap items-center gap-2">
                  <code className="font-mono">{fn.name}</code>
                  <ArrowRight className="h-3 w-3 text-low-emphasis" />
                  <code className="font-mono font-semibold">{fn.file}</code>
                  <span className={noCheck ? "ml-auto text-warning-800" : "ml-auto text-green-700"}>
                    {noCheck ? withCode(t("MIGRATE.NOCHECK_ADDED")) : t("MIGRATE.CONVERTED_OK")}
                  </span>
                </div>
                {fn.warnings
                  .filter((warning) => !warning.includes(TS_NOCHECK))
                  .map((warning) => (
                    <p key={warning} className="text-warning-800">
                      {warning}
                    </p>
                  ))}
              </li>
            );
          })}
        </ul>
        <p className="text-xs text-medium-emphasis">{withCode(t("MIGRATE.TS_ONLY"))}</p>
      </section>

      <section className="flex flex-col gap-2">
        <p className="flex items-center gap-2 text-sm font-semibold">
          <PackageOpen className="h-4 w-4" />
          {t("MIGRATE.PACKAGES")}
          {report.conflicts.length > 0 && (
            <span className="rounded-full bg-warning-50 px-2 py-0.5 text-xs font-medium text-warning-800">
              {t("MIGRATE.VERSION_CONFLICTS", { count: report.conflicts.length })}
            </span>
          )}
        </p>
        <ul className="flex flex-col divide-y rounded-md border text-xs">
          {packages.map(([name, version]) => {
            const conflict = report.conflicts.find((item) => item.package === name);
            return (
              <li key={name} className="flex flex-wrap items-center gap-2 px-3 py-2">
                <code className="font-mono font-semibold">{name}</code>
                <code className="font-mono text-medium-emphasis">{version}</code>
                {conflict && (
                  <span className="ml-auto text-warning-800">
                    {t("MIGRATE.CONFLICT_CHOSEN", { versions: conflict.versions.join(", "), chosen: conflict.chosen })}
                  </span>
                )}
              </li>
            );
          })}
        </ul>
      </section>

      {report.warnings.length > 0 && (
        <section className="flex flex-col gap-2">
          <p className="text-sm font-semibold">{t("MIGRATE.FOUND")}</p>
          <ul className="flex flex-col gap-1 rounded-md border border-warning-200 bg-warning-50 px-3 py-2 text-xs text-warning-800">
            {report.warnings.map((warning) => (
              <li key={warning} className="flex items-start gap-1.5">
                <AlertTriangle className="mt-0.5 h-3 w-3 shrink-0" />
                <span>{warning}</span>
              </li>
            ))}
          </ul>
        </section>
      )}
    </div>
  );
};

/**
 * "Migrate old functions": a dry run shows what would be converted (files, merged packages, version conflicts,
 * warnings); "Create first commit" writes it as the first commit of an empty workspace. Nothing goes live until a deploy.
 */
export const MigrateDialog = ({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const dryRun = useMigrateFunctions();
  const apply = useMigrateFunctions();
  const { mutate: runDry, reset: resetDry } = dryRun;

  useEffect(() => {
    if (open) runDry({ dryRun: true });
    else resetDry();
  }, [open, runDry, resetDry]);

  const create = async () => {
    try {
      const report = await apply.mutateAsync({ dryRun: false });
      showSuccessToast({ description: t("MIGRATE.DONE", { commit: shortId(report.commitId) }) });
      onOpenChange(false);
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("MIGRATE.FAILED") });
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-2xl">
        <DialogHeader>
          <DialogTitle>{t("MIGRATE.TITLE")}</DialogTitle>
          <DialogDescription>{t("MIGRATE.DESCRIPTION")}</DialogDescription>
        </DialogHeader>

        {dryRun.isPending && (
          <p className="flex items-center gap-2 py-8 text-sm text-medium-emphasis">
            <Loader2 className="h-4 w-4 animate-spin" />
            {t("MIGRATE.CHECKING")}
          </p>
        )}
        {dryRun.isError && (
          <div className="flex flex-col items-start gap-2 rounded-md border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800">
            <span>{errorInfo(dryRun.error).message ?? t("MIGRATE.DRY_RUN_FAILED")}</span>
            <Button size="sm" variant="outline" className="gap-1.5" onClick={() => runDry({ dryRun: true })}>
              <RotateCcw className="h-3.5 w-3.5" />
              {t("common:RETRY")}
            </Button>
          </div>
        )}
        {dryRun.data && <ReportBody report={dryRun.data} />}

        <DialogFooter className="flex-wrap items-center gap-2 sm:justify-between">
          <p className="text-xs text-medium-emphasis">{t("MIGRATE.KEEP_RUNNING")}</p>
          <div className="flex gap-2">
            <Button variant="outline" onClick={() => onOpenChange(false)}>
              {t("common:CANCEL")}
            </Button>
            <Button
              onClick={() => create()}
              disabled={!dryRun.data || dryRun.data.functions.length === 0 || apply.isPending}
              className="gap-1.5"
            >
              {apply.isPending && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
              {t("MIGRATE.CREATE_COMMIT")}
            </Button>
          </div>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
