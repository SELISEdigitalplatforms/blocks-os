import { AlertTriangle, CircleX, Info, Plus } from "lucide-react";
import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { groupByFile, type IProblem } from "@/modules/logic/function-app/components/problems/problem-model";
import { useProblems } from "@/modules/logic/function-app/components/problems/use-problems";
import { useProblemsStore } from "@/modules/logic/function-app/components/problems/problems-store";
import { revealInFile } from "@/modules/logic/function-app/components/problems/reveal";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

const SEVERITY_ICON = { error: CircleX, warning: AlertTriangle, info: Info } as const;

const ProblemRow = ({ problem }: Readonly<{ problem: IProblem }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const addPackage = useProblemsStore((state) => state.addPackage);
  const [adding, setAdding] = useState(false);
  const Icon = SEVERITY_ICON[problem.severity];
  const path = problem.path;

  const add = async () => {
    if (!problem.packageName || !addPackage) return;
    setAdding(true);
    try {
      await addPackage(problem.packageName);
    } finally {
      setAdding(false);
    }
  };

  return (
    <div className="wbx-problem" style={{ cursor: "default" }}>
      <Icon className="wbx-problem-icon h-3.5 w-3.5 shrink-0" data-severity={problem.severity} aria-hidden="true" />
      {path ? (
        <button type="button" className="wbx-problem-text wbx-problem-go" onClick={() => revealInFile(path, problem.line, problem.column)}>
          {problem.message}
          {problem.code && <span className="wbx-muted wbx-small wbx-mono"> {problem.code}</span>}
        </button>
      ) : (
        <span className="wbx-problem-text">
          {problem.message}
          {problem.code && <span className="wbx-muted wbx-small wbx-mono"> {problem.code}</span>}
        </span>
      )}
      {problem.packageName && (
        <button type="button" className="wbx-btn" disabled={adding || !addPackage} onClick={add}>
          <Plus className="h-3 w-3" />
          <span>{t("RUNS_PANEL.PROBLEMS_ADD_BUTTON")}</span>
        </button>
      )}
      {path && (
        <button type="button" className="wbx-link wbx-small" onClick={() => revealInFile(path, problem.line, problem.column)}>
          {problem.group ? t("SECURITY.AT", { path, line: problem.line }) : t("RUNS_PANEL.PROBLEMS_AT", { line: problem.line, column: problem.column })}
        </button>
      )}
    </div>
  );
};

/** The Problems view (side bar), grouped by file; a click jumps to the line. It lists what the editors found, imports of packages that are not installed, the last build's findings and the security check of the last saved version. */
export const ProblemsPanel = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { problems } = useProblems();
  if (problems.length === 0) return <p className="wbx-empty">{t("RUNS_PANEL.PROBLEMS_NONE")}</p>;
  return (
    <div className="wbx-scroll" style={{ height: "100%", paddingBottom: 6 }}>
      {groupByFile(problems).map((group) => (
        <div key={group.group ?? group.path ?? "build"}>
          <div className="wbx-group-head">
            <span>{group.group ?? group.path ?? t("RUNS_PANEL.PROBLEMS_BUILD")}</span>
            <span className="wbx-tag">{group.items.length}</span>
          </div>
          {group.items.map((problem) => (
            <ProblemRow key={problem.id} problem={problem} />
          ))}
        </div>
      ))}
    </div>
  );
};
