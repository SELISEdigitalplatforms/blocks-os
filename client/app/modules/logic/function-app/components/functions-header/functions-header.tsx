import { useEffect, useState } from "react";
import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FileInput, History, Loader2, Rocket, Send } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { PageHeader } from "@/components/page-header/page-header";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { FunctionsStatusLine } from "@/modules/logic/function-app/components/functions-header/functions-status-line";
import { SCM_IDS } from "@/modules/logic/function-app/components/scm/scm-open";
import { MigrateDialog } from "@/modules/logic/function-app/components/migrate-dialog/migrate-dialog";
import { registerCommand, runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";

const FALLBACK = { fallback: true };

/**
 * The default Import (until a feature registers its own `functions.import`) and the Deploy button state. Deploy itself
 * is Source Control's `functions.deploy` (review, then progress).
 */
const useHeaderActions = () => {
  const { data: workspace } = useWorkspace();
  const { data: settings } = useFunctionAppSettings();
  const { data: deploys } = useDeploys(1);
  const [isImportOpen, setIsImportOpen] = useState(false);
  const running = deploys?.items.some((item) => item.status === "queued" || item.status === "running") ?? false;
  const head = workspace?.headCommitId ?? null;
  const canDeploy = changeCount(workspace) > 0 || (!!head && head !== (settings?.deployedCommitId ?? null));

  useEffect(() => registerCommand(WORKBENCH_COMMANDS.IMPORT, () => setIsImportOpen(true), FALLBACK), []);

  const dialogs = <MigrateDialog open={isImportOpen} onOpenChange={setIsImportOpen} />;
  return { dialogs, canDeploy, isRunning: running };
};

/** The Functions page header (OS style): title, live status line, and Import · Playground · History · Deploy. */
export const FunctionsHeader = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { dialogs, canDeploy, isRunning } = useHeaderActions();

  return (
    <>
      <PageHeader
        className="mb-3 sm:mb-3"
        title={t("LIST.TITLE")}
        description={<FunctionsStatusLine />}
        actions={
          <div className="flex flex-wrap items-center justify-end gap-2">
            <Button variant="outline" className="gap-1.5" onClick={() => runCommand(WORKBENCH_COMMANDS.IMPORT)}>
              <FileInput className="h-4 w-4" />
              <span>{t("HEADER.MIGRATE")}</span>
            </Button>
            <Button variant="outline" className="gap-1.5" asChild>
              <Link to={scoped(FUNCTION_APP_ROUTES.PLAYGROUND)}>
                <Send className="h-4 w-4" />
                <span>{t("WORKBENCH.PLAYGROUND")}</span>
              </Link>
            </Button>
            <Button variant="outline" className="gap-1.5" onClick={() => runCommand(WORKBENCH_COMMANDS.SHOW_VIEW, SCM_IDS.VIEW)}>
              <History className="h-4 w-4" />
              <span>{t("HEADER.HISTORY")}</span>
            </Button>
            <Button className="gap-1.5" disabled={!canDeploy && !isRunning} onClick={() => runCommand(WORKBENCH_COMMANDS.DEPLOY)}>
              {isRunning ? <Loader2 className="h-4 w-4 animate-spin" /> : <Rocket className="h-4 w-4" />}
              <span>{isRunning ? t("HEADER.DEPLOYING") : t("HEADER.DEPLOY")}</span>
            </Button>
          </div>
        }
      />
      {dialogs}
    </>
  );
};
