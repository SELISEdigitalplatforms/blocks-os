import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";

/** "You · Editor": how the code editor behaves for this person. Format on save is off until they turn it on. */
export const EditorSection = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const formatOnSave = useWorkbenchPrefs((state) => state.prefs.formatOnSave);
  const update = useWorkbenchPrefs((state) => state.update);

  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.EDITOR")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.EDITOR_HINT")}</p>
      <div className="se-row">
        <button
          type="button"
          role="switch"
          className="wb-toggle"
          aria-checked={formatOnSave}
          aria-label={t("SETTINGS_TAB.FORMAT_ON_SAVE")}
          onClick={() => update({ formatOnSave: !formatOnSave })}
        />
        <span className="flex flex-col">
          <span>{t("SETTINGS_TAB.FORMAT_ON_SAVE")}</span>
          <span className="se-hint">{t("SETTINGS_TAB.FORMAT_ON_SAVE_HINT")}</span>
        </span>
      </div>
    </div>
  );
};
