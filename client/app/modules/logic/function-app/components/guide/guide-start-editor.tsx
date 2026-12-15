import { useNavigate } from "react-router";
import { Check } from "lucide-react";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { useGuideStore } from "@/modules/logic/function-app/components/guide/guide-store";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { GUIDE_STEPS, STEP_COMMAND, type IGuideStep } from "@/modules/logic/function-app/constants/guide-steps";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { functionPaths, presentFiles } from "@/modules/logic/function-app/utils/workspace";

/** The file whose settings "Set how it starts" opens: the open function, else the first one. */
const useSettingsTarget = () => {
  const { data: workspace } = useWorkspace();
  const functions = [...functionPaths(presentFiles(workspace).map((file) => file.path)).values()];
  // The selector returns a string (or null), never a new array: a new value on every read makes React re-render forever.
  const openFunction = useEditorStore(
    (state) => state.layout.groups.flatMap((group) => group.tabs).find((tab) => tab.kind === "file" && functions.includes(tab.target))?.target ?? null,
  );
  return openFunction ?? functions[0] ?? null;
};

/** GET STARTED page: five steps, each with a check kept for the person and a button that does it. */
export const GuideStartEditor = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { done, toggle } = useGuideStore();
  const settingsTarget = useSettingsTarget();

  const run = (step: IGuideStep) => {
    const command = STEP_COMMAND[step.action];
    if (command) runCommand(command);
    else if (step.action === "playground") navigate(scoped(FUNCTION_APP_ROUTES.PLAYGROUND));
    else if (settingsTarget) runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, settingsTarget);
  };

  return (
    <div className="wbx-page">
      <div className="wbx-page-narrow">
        <h1>{t("GUIDE.START_TITLE")}</h1>
        <p className="wbx-muted">{t("GUIDE.START_TEXT", { done: done.length, total: GUIDE_STEPS.length })}</p>
        <div className="wbx-steps">
          {GUIDE_STEPS.map((step, index) => {
            const isDone = done.includes(step.id);
            const needsFunction = step.action === "openSettings" && !settingsTarget;
            return (
              <div key={step.id} className="wbx-step">
                <button
                  type="button"
                  className="wbx-check"
                  data-done={isDone}
                  style={{ width: 20, height: 20, background: "none", cursor: "pointer" }}
                  aria-pressed={isDone}
                  aria-label={t("GUIDE.MARK_DONE", { step: step.title })}
                  onClick={() => toggle(step.id)}
                >
                  <Check className="h-3 w-3" />
                </button>
                <div className="wbx-step-body">
                  <div className="wbx-step-title">{t("GUIDE.STEP_TITLE", { number: index + 1, title: step.title })}</div>
                  <p className="wbx-muted" style={{ margin: "2px 0 8px" }}>
                    {step.text}
                  </p>
                  <button type="button" className="wbx-btn wbx-btn-primary" disabled={needsFunction} onClick={() => run(step)}>
                    {step.button}
                  </button>
                  {needsFunction && <span className="wbx-muted wbx-small"> {t("GUIDE.NEEDS_FUNCTION")}</span>}
                </div>
              </div>
            );
          })}
        </div>
      </div>
    </div>
  );
};
