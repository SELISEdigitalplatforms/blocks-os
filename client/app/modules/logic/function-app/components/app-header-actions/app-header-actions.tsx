import { useState } from "react";
import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { History, Loader2, Plus, Rocket } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { useEnvironmentName } from "@/modules/logic/function-app/components/app-status-line/app-status-line";
import { CommitDialog } from "@/modules/logic/function-app/components/commit-dialog/commit-dialog";
import { DeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-dialog";
import { MigrateDialog } from "@/modules/logic/function-app/components/migrate-dialog/migrate-dialog";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";

interface ICommitDeployButtonsProps {
  /** Controlled commit dialog, so a "Commit" button elsewhere on the page opens the same one. */
  commitOpen: boolean;
  onCommitOpenChange: (open: boolean) => void;
  /** Saves pending edits before the commit dialog reads the working copy. */
  onBeforeCommit?: () => Promise<boolean>;
  /** Pages about settings (middleware, packages) show only Commit. */
  showDeploy?: boolean;
  /** The commit button as the page's main action. */
  primaryCommit?: boolean;
}

/** "Commit (4)" and "Deploy to dev" with their dialogs; shared by the list and the detail page. */
export const CommitDeployButtons = ({
  commitOpen,
  onCommitOpenChange,
  onBeforeCommit,
  showDeploy = true,
  primaryCommit = false,
}: ICommitDeployButtonsProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const environment = useEnvironmentName();
  const { data: workspace } = useWorkspace();
  const { data: settings } = useFunctionAppSettings();
  const [deploying, setDeploying] = useState<{ commitId: string; previousLive: string | null; runningDeployId?: string } | null>(null);
  const { data: deploys } = useDeploys(1);
  const running = deploys?.items.find((item) => item.status === "queued" || item.status === "running");
  const changes = changeCount(workspace);
  const head = workspace?.headCommitId ?? null;
  const canDeploy = !!head && head !== settings?.deployedCommitId;

  const openCommit = async () => {
    if (onBeforeCommit && !(await onBeforeCommit())) return;
    onCommitOpenChange(true);
  };

  return (
    <>
      <Button size="sm" variant={primaryCommit ? "default" : "outline"} onClick={() => openCommit()} disabled={!workspace}>
        {changes > 0 ? t("HEADER.COMMIT_COUNT", { count: changes }) : t("HEADER.COMMIT")}
      </Button>
      {showDeploy && running && (
        <Button
          size="sm"
          variant="outline"
          className="gap-1.5"
          onClick={() =>
            setDeploying({ commitId: running.commitId ?? "", previousLive: settings?.deployedCommitId ?? null, runningDeployId: running.deployId })
          }
        >
          <Loader2 className="h-3.5 w-3.5 animate-spin" />
          {t("HEADER.DEPLOYING")}
        </Button>
      )}
      {showDeploy && !running && (
        <Button
          size="sm"
          className="gap-1.5"
          onClick={() => head && setDeploying({ commitId: head, previousLive: settings?.deployedCommitId ?? null })}
          disabled={!canDeploy}
        >
          <Rocket className="h-3.5 w-3.5" />
          {t("HEADER.DEPLOY_TO", { environment })}
        </Button>
      )}
      <CommitDialog open={commitOpen} onOpenChange={onCommitOpenChange} />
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
};

interface IAppHeaderActionsProps {
  showNewFunction: boolean;
  onNewFunction: () => void;
  commitOpen: boolean;
  onCommitOpenChange: (open: boolean) => void;
}

/** The list page's header buttons: Migrate old functions, History, Commit, New function, Deploy. */
export const AppHeaderActions = ({ showNewFunction, onNewFunction, commitOpen, onCommitOpenChange }: IAppHeaderActionsProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const [isMigrateOpen, setIsMigrateOpen] = useState(false);

  return (
    <div className="flex shrink-0 flex-wrap items-center gap-2">
      <Button size="sm" variant="outline" onClick={() => setIsMigrateOpen(true)}>
        {t("HEADER.MIGRATE")}
      </Button>
      <Button size="sm" variant="outline" className="gap-1.5" asChild>
        <Link to={scoped(FUNCTION_APP_ROUTES.HISTORY)}>
          <History className="h-3.5 w-3.5" />
          {t("HEADER.HISTORY")}
        </Link>
      </Button>
      {showNewFunction && (
        <Button size="sm" variant="outline" className="gap-1.5" onClick={onNewFunction}>
          <Plus className="h-3.5 w-3.5" />
          {t("HEADER.NEW_FUNCTION")}
        </Button>
      )}
      <CommitDeployButtons commitOpen={commitOpen} onCommitOpenChange={onCommitOpenChange} />
      <MigrateDialog open={isMigrateOpen} onOpenChange={setIsMigrateOpen} />
    </div>
  );
};
