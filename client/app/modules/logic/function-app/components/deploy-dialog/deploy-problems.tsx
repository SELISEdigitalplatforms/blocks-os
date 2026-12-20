import { useT } from "@seliseblocks/genesis-os";
import { AlertTriangle, XCircle } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { FUNCTION_APP_MODULE, WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { STEP_KEYS } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-list";
import { openFile } from "@/modules/logic/function-app/components/workbench/extensions";
import { revealInFile } from "@/modules/logic/function-app/components/problems/reveal";
import { cappedGroups, deployFailure, deployWarnings, locationOfFinding, problemGroups, shownFindings } from "@/modules/logic/function-app/utils/deploy-failure";
import { isPackageProblem } from "@/modules/logic/function-app/utils/deploy-steps";
import type { IBuildFinding, IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";

/** A deploy report can hold thousands of findings; the dialog lists the first ones and counts the rest. */
export const MAX_SHOWN_PROBLEMS = 50;

interface IFindingRowProps {
  finding: IBuildFinding;
  tone: "error" | "warning";
  onClose: () => void;
}

/** The place a finding points to as a link that opens the file at its line, or the page that fixes the problem. */
const FindingLink = ({ finding, onClose }: Readonly<Pick<IFindingRowProps, "finding" | "onClose">>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const location = locationOfFinding(finding);
  const open = (run: () => void) => () => {
    onClose();
    run();
  };
  if (isPackageProblem(finding.code)) {
    return (
      <Button size="sm" variant="outline" onClick={open(() => openFile(WORKSPACE_PATHS.PACKAGE_JSON))}>
        {t("SCM.OPEN_PACKAGES")}
      </Button>
    );
  }
  if (finding.code === "FN_DEPLOY_ACTION_IN_USE") {
    return (
      <Button size="sm" variant="outline" onClick={open(() => openFile(WORKSPACE_PATHS.ACTIONS))}>
        {t("SCM.OPEN_ACTIONS")}
      </Button>
    );
  }
  if (!location) return null;
  const { path, line, column } = location;
  return (
    <button
      type="button"
      className="se-mono text-xs font-semibold text-primary hover:underline"
      onClick={open(() => (line ? revealInFile(path, line, column ?? 1) : openFile(path)))}
    >
      {finding.where}
    </button>
  );
};

export const FindingRow = ({ finding, tone, onClose }: Readonly<IFindingRowProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const Icon = tone === "error" ? XCircle : AlertTriangle;
  return (
    <li className="flex gap-2">
      <Icon className="mt-0.5 h-3.5 w-3.5 shrink-0" />
      <div className="flex min-w-0 flex-col gap-1">
        <p className="break-words">{finding.message}</p>
        {finding.fix && (
          <p className="break-words">
            <strong>{t("SCM.FIX_LABEL")}</strong> <span>{finding.fix}</span>
          </p>
        )}
        <div className="flex flex-wrap items-center gap-2">
          <FindingLink finding={finding} onClose={onClose} />
          <code className="text-xs">{t("SCM.CODE", { code: finding.code })}</code>
        </div>
      </div>
    </li>
  );
};

const MoreNote = ({ count }: Readonly<{ count: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return count > 0 ? <li className="text-xs">{t("SCM.MORE_PROBLEMS", { count })}</li> : null;
};

/**
 * What the service noted about a deploy that goes on (or went live): for example workflow steps that call a function this
 * version changes. Warnings only; a failed deploy lists them under its errors.
 */
export const DeployWarnings = ({ record, onClose }: Readonly<{ record: IDeployRecord | null; onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const warnings = (record?.warnings ?? []).map((item) => ({ code: item.code, where: "", message: item.message, fix: item.fix }));
  if (warnings.length === 0) return null;
  const { shown, hidden } = shownFindings(warnings, MAX_SHOWN_PROBLEMS);
  return (
    <div className="flex flex-col gap-2 rounded-md border border-warning-200 bg-warning-50 px-4 py-3 text-sm text-warning-800" data-testid="deploy-warnings">
      <h4 className="text-xs font-semibold uppercase">{t("SCM.WARNINGS", { count: warnings.length })}</h4>
      <ul className="flex flex-col gap-2.5">
        {shown.map((finding) => (
          <FindingRow key={finding.key} finding={finding} tone="warning" onClose={onClose} />
        ))}
        <MoreNote count={hidden} />
      </ul>
    </div>
  );
};

/** Every error of a failed deploy, grouped by the step it belongs to, then its warnings. */
export const DeployProblems = ({ record, onClose }: Readonly<{ record: IDeployRecord | null; onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { titleKey } = deployFailure(record);
  const groups = problemGroups(record);
  const warnings = deployWarnings(record);
  const total = groups.reduce((sum, group) => sum + group.findings.length, 0);
  const capped = cappedGroups(groups, MAX_SHOWN_PROBLEMS);
  const shownWarnings = shownFindings(warnings, MAX_SHOWN_PROBLEMS);
  return (
    <div className="flex min-h-0 flex-col gap-3">
      <div className="flex min-h-0 flex-col gap-3 rounded-md border border-red-200 bg-red-50 px-4 py-3 text-sm text-red-800">
        <p className="font-semibold">{t(titleKey)}</p>
        {total > 1 && <p className="text-xs">{t("SCM.PROBLEM_COUNT", { count: total })}</p>}
        <div className="flex min-h-40 flex-col gap-3 overflow-y-auto pr-1" data-testid="deploy-problems-list">
          {capped.map((group) => (
            <section key={group.step ?? "other"} className="flex flex-col gap-2">
              {group.step && <h4 className="text-xs font-semibold uppercase">{t(STEP_KEYS[group.step])}</h4>}
              <ul className="flex flex-col gap-2.5">
                {group.shown.map((finding) => (
                  <FindingRow key={finding.key} finding={finding} tone="error" onClose={onClose} />
                ))}
                <MoreNote count={group.hidden} />
              </ul>
            </section>
          ))}
        </div>
      </div>
      {warnings.length > 0 && (
        <div className="flex shrink-0 flex-col gap-2 rounded-md border border-warning-200 bg-warning-50 px-4 py-3 text-sm text-warning-800">
          <h4 className="text-xs font-semibold uppercase">{t("SCM.WARNINGS", { count: warnings.length })}</h4>
          <ul className="flex max-h-40 flex-col gap-2.5 overflow-y-auto pr-1">
            {shownWarnings.shown.map((finding) => (
              <FindingRow key={finding.key} finding={finding} tone="warning" onClose={onClose} />
            ))}
            <MoreNote count={shownWarnings.hidden} />
          </ul>
        </div>
      )}
    </div>
  );
};
