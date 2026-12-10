import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Check, ChevronDown, LayoutDashboard, Loader2, Rocket, X } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { PageHeader } from "@/components/page-header/page-header";
import { MoreMenu } from "@/modules/logic/function-app/components/functions-header/more-menu";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { FunctionsStatusLine } from "@/modules/logic/function-app/components/functions-header/functions-status-line";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { DeployStepsPopover } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-panel";
import { useDeployStatus } from "@/modules/logic/function-app/hooks/use-deploy-status";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";

/**
 * The Deploy button state. Deploy itself is Source Control's `functions.deploy` (review, then progress).
 */
const useHeaderActions = () => {
  const { data: workspace } = useWorkspace();
  const { data: settings } = useFunctionAppSettings();
  const head = workspace?.headCommitId ?? null;
  const canDeploy = changeCount(workspace) > 0 || (!!head && head !== (settings?.deployedCommitId ?? null));

  return { canDeploy, isLive: !!settings?.deployedCommitId };
};

/**
 * The Deploy button. While a deploy runs: "Deploying v9 · 7/9 ▾" with a thin progress bar; for two minutes after it
 * ends: "v9 is live ▾" or "v9 failed ▾". Both open the steps panel of that deploy; then it is "Deploy" again.
 */
const DeployButton = ({ canDeploy }: Readonly<{ canDeploy: boolean }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const status = useDeployStatus();
  const shown = status.running ?? status.justEnded;
  if (!shown) {
    return (
      <Button className="gap-1.5" disabled={!canDeploy} onClick={() => runCommand(WORKBENCH_COMMANDS.DEPLOY)}>
        <Rocket className="h-4 w-4" />
        <span>{t("HEADER.DEPLOY")}</span>
      </Button>
    );
  }
  const name = status.versionName(shown.commitId);
  let icon = <Loader2 className="h-4 w-4 animate-spin" />;
  let label = t("HEADER.DEPLOYING_STEP", { name, index: status.index, total: status.total });
  let tone = "";
  if (!status.running) {
    const ok = shown.status === "succeeded";
    icon = ok ? <Check className="h-4 w-4" /> : <X className="h-4 w-4" />;
    label = t(ok ? "HEADER.DEPLOY_LIVE" : "HEADER.DEPLOY_FAILED", { name });
    tone = ok ? "bg-success text-white hover:bg-success/90" : "bg-error text-white hover:bg-error/90";
  }
  const tip = status.running ? t("HEADER.DEPLOYING_TIP", { step: status.stepName }) : t("HEADER.RESULT_TIP");
  return (
    <DeployStepsPopover deploy={{ deployId: shown.deployId, commitId: shown.commitId }}>
      <Button className={cn("relative gap-1.5 overflow-hidden", tone)} title={tip} aria-label={`${label}. ${tip}`}>
        {icon}
        <span>{label}</span>
        <ChevronDown className="h-3.5 w-3.5" />
        {status.running && (
          <span aria-hidden="true" className="absolute inset-x-0 bottom-0 h-0.5 bg-primary-foreground/30">
            <span className="block h-full bg-primary-foreground transition-all" style={{ width: `${status.percent}%` }} />
          </span>
        )}
      </Button>
    </DeployStepsPopover>
  );
};

/** The Functions page header (OS style): title, live status line, and Dashboard, More and Deploy. */
export const FunctionsHeader = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { canDeploy, isLive } = useHeaderActions();

  return (
    <PageHeader
      className="mb-3 sm:mb-3"
      title={t("LIST.TITLE")}
      description={<FunctionsStatusLine />}
      actions={
        <div className="flex flex-wrap items-center justify-end gap-2">
          <Button variant="outline" className="gap-2 border-primary/40 text-primary hover:bg-primary/10 hover:text-primary" asChild>
            <Link to={scoped(FUNCTION_APP_ROUTES.DASHBOARD)}>
              <LayoutDashboard className="h-4 w-4" />
              <span>{t("DASHBOARD.TITLE")}</span>
              <span
                aria-hidden="true"
                className={cn("h-2 w-2 rounded-full", isLive ? "bg-success shadow-[0_0_6px_hsl(var(--success))] motion-safe:animate-pulse" : "bg-muted-foreground")}
              />
            </Link>
          </Button>
          <MoreMenu />
          <DeployButton canDeploy={canDeploy} />
        </div>
      }
    />
  );
};
