import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionPage, useSettingsNav } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";

/** The functions that use a name or package, each opening that function's Uses page; "Not used yet" when none does. */
export const UsedBy = ({ ids }: Readonly<{ ids: readonly string[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const go = useSettingsNav((state) => state.go);
  if (ids.length === 0) return <span className="se-hint">{t("SETTINGS_TAB.NOT_USED_YET")}</span>;
  return (
    <span className="se-chips">
      {ids.map((id) => (
        <button key={id} type="button" className="se-pill se-mono" title={t("SETTINGS_TAB.OPEN_FUNCTION", { name: id })} onClick={() => go(functionPage(id, "uses"))}>
          {id}
        </button>
      ))}
    </span>
  );
};
