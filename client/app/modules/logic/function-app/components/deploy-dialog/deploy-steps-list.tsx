import { useT } from "@seliseblocks/genesis-os";
import { CheckCircle2, Circle, Loader2, MinusCircle, XCircle } from "lucide-react";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IDeployStep, StepState } from "@/modules/logic/function-app/utils/deploy-steps";
import { formatDuration } from "@/modules/logic/functions/utils/format";

const ICON: Record<StepState, typeof Circle> = {
  done: CheckCircle2,
  running: Loader2,
  waiting: Circle,
  failed: XCircle,
  skipped: MinusCircle,
};

const MUTED = "text-low-emphasis";

const COLOR: Record<StepState, string> = {
  done: "text-success",
  running: "animate-spin text-primary",
  waiting: MUTED,
  failed: "text-error",
  skipped: MUTED,
};

export const STEP_KEYS: Record<IDeployStep["key"], string> = {
  codeCheck: "DEPLOY.STEP_CODE_CHECK",
  typeCheck: "DEPLOY.STEP_TYPE_CHECK",
  lintCheck: "DEPLOY.STEP_LINT_CHECK",
  bundle: "DEPLOY.STEP_BUNDLE",
  install: "DEPLOY.STEP_INSTALL",
  packageCheck: "DEPLOY.STEP_PACKAGE_CHECK",
  buildImage: "DEPLOY.STEP_BUILD_IMAGE",
  startCheck: "DEPLOY.STEP_START_CHECK",
  switchTraffic: "DEPLOY.STEP_SWITCH_TRAFFIC",
};

const StepDetail = ({ step }: { step: IDeployStep }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (step.state === "failed" && step.problems > 0) return <span className="text-error">{t("DEPLOY.PROBLEMS", { count: step.problems })}</span>;
  if (step.state === "done" || step.state === "failed") return <span>{step.durationMs === null ? "" : formatDuration(step.durationMs)}</span>;
  if (step.state === "running") return <span className="text-primary">{t("DEPLOY.RUNNING")}</span>;
  if (step.state === "skipped") return <span>{t("DEPLOY.SKIPPED")}</span>;
  return <span>{t("DEPLOY.WAITING")}</span>;
};

/** The seven steps of a deploy with their state and time. */
export const DeployStepsList = ({ steps }: { steps: IDeployStep[] }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <ol className="flex flex-col gap-2" aria-label={t("DEPLOY.STEPS")}>
      {steps.map((step) => {
        const Icon = ICON[step.state];
        return (
          <li key={step.key} className="flex items-center gap-2.5 text-sm">
            <Icon className={cn("h-4 w-4 shrink-0", COLOR[step.state])} />
            <span className={cn("flex-1", step.state === "skipped" && MUTED)}>{t(STEP_KEYS[step.key])}</span>
            <span className="text-xs text-medium-emphasis">
              <StepDetail step={step} />
            </span>
          </li>
        );
      })}
    </ol>
  );
};
