import { AlertTriangle, CircleX } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { useProblems, useProblemsRuntime } from "@/modules/logic/function-app/components/problems/use-problems";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

/** The panel tab this item opens (the same id the shell uses). */
const PROBLEMS_TAB = "problems";

/**
 * Error and warning counts in the status bar; opens the PROBLEMS tab. It is mounted all the time, so it also keeps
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
      onClick={() => runCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, PROBLEMS_TAB)}
    >
      <CircleX className="h-3 w-3" />
      <span>{counts.errors}</span>
      <AlertTriangle className="h-3 w-3" />
      <span>{counts.warnings}</span>
    </button>
  );
};
