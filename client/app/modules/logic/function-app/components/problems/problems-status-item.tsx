import { AlertTriangle, CircleX } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { useProblems, useProblemsRuntime } from "@/modules/logic/function-app/components/problems/use-problems";
import { PROBLEMS_VIEW } from "@/modules/logic/function-app/components/workbench/builtins/status-items";
import { ActivityBadge } from "@/modules/logic/function-app/components/workbench/parts/activity-badge";
import { showView } from "@/modules/logic/function-app/components/workbench/state/side-bar";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

/**
 * Error and warning counts in the status bar; opens the Problems view. It is mounted all the time, so it also keeps
 * Monaco in step (typed SDK, package warnings, quick fix) for as long as the workbench is open.
 */
export const ProblemsStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  useProblemsRuntime();
  const { counts } = useProblems();
  return (
    <button
      type="button"
      className="wb-status-item"
      aria-label={t("WORKBENCH.STATUS_PROBLEMS", { errors: counts.errors, warnings: counts.warnings })}
      onClick={() => showView(PROBLEMS_VIEW)}
    >
      <CircleX className="h-3 w-3" />
      <span>{counts.errors}</span>
      <AlertTriangle className="h-3 w-3" />
      <span>{counts.warnings}</span>
    </button>
  );
};

/** The number on the Problems icon: errors only (warnings do not stop a deploy). */
export const ProblemsBadge = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { counts } = useProblems();
  return <ActivityBadge count={counts.errors} tone="error" label={t("WORKBENCH.BADGE_ERRORS", { count: counts.errors })} />;
};
