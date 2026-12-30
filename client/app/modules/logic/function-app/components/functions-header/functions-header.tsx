import { useEffect, useState } from "react";
import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { ChevronDown, LayoutDashboard, Loader2, Rocket } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { PageHeader } from "@/components/page-header/page-header";
import { MoreMenu } from "@/modules/logic/function-app/components/functions-header/more-menu";
import {
  FUNCTION_APP_MODULE,
  FUNCTION_APP_ROUTES,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { FunctionsStatusLine } from "@/modules/logic/function-app/components/functions-header/functions-status-line";
import {
  runCommand,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";
import { DeployStepsPopover } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-panel";
import { useDeployLimit } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { linePlace } from "@/modules/logic/function-app/components/deploy-dialog/deploy-queue";
import {
  useDeployStatus,
  type IDeployStatus,
} from "@/modules/logic/function-app/hooks/use-deploy-status";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";
import { useCan } from "@/lib/feature-access/feature-access-context";

/**
 * The Deploy button state. Deploy itself is Source Control's `functions.deploy` (review, then progress).
 */
const useHeaderActions = () => {
  const { data: workspace } = useWorkspace();
  const { data: settings } = useFunctionAppSettings();
  const head = workspace?.headCommitId ?? null;
  const canDeploy =
    changeCount(workspace) > 0 || (!!head && head !== (settings?.deployedCommitId ?? null));

  return { canDeploy, isLive: !!settings?.deployedCommitId };
};

/** The builds-per-hour message while the project is limited (a 429 answered it); null once the time passed. */
const useBuildLimit = (): string | null => {
  const { until, message } = useDeployLimit();
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!until || until <= Date.now()) return undefined;
    const timer = setTimeout(() => setNow(Date.now()), until - Date.now() + 50);
    return () => clearTimeout(timer);
  }, [until]);
  return until && until > now ? message : null;
};

/** The result of a deploy that ended less than two minutes ago: a small badge ("v9 live" / "v9 failed") that opens its steps. */
const ResultBadge = ({ status }: Readonly<{ status: IDeployStatus }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { justEnded } = status;
  if (!justEnded) return null;
  const name = status.versionName(justEnded.commitId);
  const ok = justEnded.status === "succeeded";
  const label = t(ok ? "HEADER.RESULT_LIVE" : "HEADER.RESULT_FAILED", { name });
  let tip = t("HEADER.RESULT_LIVE_TIP", { name });
  if (!ok)
    tip = status.failedStepName
      ? t("HEADER.RESULT_FAILED_TIP_AT", { name, step: status.failedStepName })
      : t("HEADER.RESULT_FAILED_TIP", { name });
  return (
    <DeployStepsPopover deploy={{ deployId: justEnded.deployId, commitId: justEnded.commitId }}>
      <Button variant="outline" size="sm" className="gap-1.5" title={tip} aria-label={tip}>
        <span
          aria-hidden="true"
          className={cn("h-2 w-2 rounded-full", ok ? "bg-success" : "bg-error")}
        />
        <span>{label}</span>
        <ChevronDown className="h-3.5 w-3.5" />
      </Button>
    </DeployStepsPopover>
  );
};

/**
 * The Deploy button. While a deploy runs: "Deploying v9 · 7/9 ▾" with a thin progress bar, opening the steps panel.
 * Otherwise it is always the working "Deploy" button; the last result sits beside it as a badge for two minutes.
 */
const DeployButton = ({ canDeploy }: Readonly<{ canDeploy: boolean }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const status = useDeployStatus();
  const { running } = status;
  const limited = useBuildLimit();
  if (!running) {
    return (
      <>
        <ResultBadge status={status} />
        <Button
          className="gap-1.5"
          disabled={!canDeploy || !!limited}
          title={limited ?? undefined}
          onClick={() => runCommand(WORKBENCH_COMMANDS.DEPLOY)}
        >
          <Rocket className="h-4 w-4" />
          <span>{t("HEADER.DEPLOY")}</span>
        </Button>
      </>
    );
  }
  const place =
    running.status === "queued" && running.queuePosition
      ? linePlace(running.queuePosition, t)
      : null;
  const name = status.versionName(running.commitId);
  const label = place
    ? t("HEADER.WAITING_SLOT", { name, place })
    : t("HEADER.DEPLOYING_STEP", { name, index: status.index, total: status.total });
  // A second deploy is refused while this one runs: the tip says so.
  const tip = `${t("HEADER.DEPLOYING_TIP", { step: place ? t("DEPLOY.WAITING_SLOT", { place }) : status.stepName })} · ${t("HEADER.DEPLOY_BUSY_TIP")}`;
  return (
    <DeployStepsPopover deploy={{ deployId: running.deployId, commitId: running.commitId }}>
      <Button
        className="relative gap-1.5 overflow-hidden"
        title={tip}
        aria-label={`${label}. ${tip}`}
      >
        <Loader2 className="h-4 w-4 animate-spin" />
        <span>{label}</span>
        <ChevronDown className="h-3.5 w-3.5" />
        <span
          aria-hidden="true"
          className="absolute inset-x-0 bottom-0 h-0.5 bg-primary-foreground/30"
        >
          <span
            className="block h-full bg-primary-foreground transition-all"
            style={{ width: `${status.percent}%` }}
          />
        </span>
      </Button>
    </DeployStepsPopover>
  );
};

/** The Functions page header (OS style): title, live status line, and Dashboard, More and Deploy. */
export const FunctionsHeader = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { canDeploy, isLive } = useHeaderActions();
  // Deploying needs `functions::manage` (SPEC37 H13).
  const canManage = useCan()("functions", "manage");

  return (
    <PageHeader
      className="mb-3 sm:mb-3"
      title={t("LIST.TITLE")}
      description={<FunctionsStatusLine />}
      actions={
        <div className="flex flex-wrap items-center justify-end gap-2">
          <Button
            variant="outline"
            className="gap-2 border-primary/40 text-primary hover:bg-primary/10 hover:text-primary"
            asChild
          >
            <Link to={scoped(FUNCTION_APP_ROUTES.DASHBOARD)}>
              <LayoutDashboard className="h-4 w-4" />
              <span>{t("DASHBOARD.TITLE")}</span>
              <span
                aria-hidden="true"
                className={cn(
                  "h-2 w-2 rounded-full",
                  isLive
                    ? "bg-success shadow-[0_0_6px_hsl(var(--success))] motion-safe:animate-pulse"
                    : "bg-muted-foreground",
                )}
              />
            </Link>
          </Button>
          <MoreMenu />
          {canManage && <DeployButton canDeploy={canDeploy} />}
        </div>
      }
    />
  );
};
