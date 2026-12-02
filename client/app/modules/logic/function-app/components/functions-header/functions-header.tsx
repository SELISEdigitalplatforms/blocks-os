import { useEffect, useState } from "react";
import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FileInput, History, Loader2, Rocket, Send } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { PageHeader } from "@/components/page-header/page-header";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { CommitDialog } from "@/modules/logic/function-app/components/commit-dialog/commit-dialog";
import { DeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-dialog";
import { FunctionsStatusLine } from "@/modules/logic/function-app/components/functions-header/functions-status-line";
import { MigrateDialog } from "@/modules/logic/function-app/components/migrate-dialog/migrate-dialog";
import { registerCommand, runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { flushDrafts } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";

interface IDeploying {
  commitId: string;
  previousLive: string | null;
  runningDeployId?: string;
}

const FALLBACK = { fallback: true };

/**
 * The default Import and Deploy (until a feature registers its own `functions.import` / `functions.deploy`): Import
 * opens the import dialog; Deploy saves open drafts, asks for a version name when there are changes, then deploys the
 * newest version.
 */
const useDefaultActions = () => {
  const { data: workspace } = useWorkspace();
  const { data: settings } = useFunctionAppSettings();
  const { data: deploys } = useDeploys(1);
  const [isImportOpen, setIsImportOpen] = useState(false);
  const [isCommitOpen, setIsCommitOpen] = useState(false);
  const [deploying, setDeploying] = useState<IDeploying | null>(null);
  const running = deploys?.items.find((item) => item.status === "queued" || item.status === "running");
  const changes = changeCount(workspace);
  const head = workspace?.headCommitId ?? null;
  const previousLive = settings?.deployedCommitId ?? null;
  const canDeploy = changes > 0 || (!!head && head !== previousLive);

  useEffect(() => {
    const deploy = async () => {
      if (running) {
        setDeploying({ commitId: running.commitId ?? "", previousLive, runningDeployId: running.deployId });
        return;
      }
      await flushDrafts();
      if (changes > 0) setIsCommitOpen(true);
      else if (head) setDeploying({ commitId: head, previousLive });
    };
    const removers = [
      registerCommand(WORKBENCH_COMMANDS.IMPORT, () => setIsImportOpen(true), FALLBACK),
      registerCommand(WORKBENCH_COMMANDS.DEPLOY, () => deploy().catch(() => undefined), FALLBACK),
    ];
    return () => removers.forEach((remove) => remove());
  }, [changes, head, previousLive, running]);

  const dialogs = (
    <>
      <MigrateDialog open={isImportOpen} onOpenChange={setIsImportOpen} />
      <CommitDialog open={isCommitOpen} onOpenChange={setIsCommitOpen} />
      {deploying && (
        <DeployDialog
          commitId={deploying.commitId}
          previousLive={deploying.previousLive}
          runningDeployId={deploying.runningDeployId}
          onClose={() => setDeploying(null)}
        />
      )}
    </>
  );
  return { dialogs, canDeploy, isRunning: !!running };
};

/** The Functions page header (OS style): title, live status line, and Import · Playground · History · Deploy. */
export const FunctionsHeader = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { dialogs, canDeploy, isRunning } = useDefaultActions();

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
            <Button variant="outline" className="gap-1.5" asChild>
              <Link to={scoped(FUNCTION_APP_ROUTES.HISTORY)}>
                <History className="h-4 w-4" />
                <span>{t("HEADER.HISTORY")}</span>
              </Link>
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
