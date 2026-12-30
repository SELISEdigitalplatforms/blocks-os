import { Check } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { THEMES, type ThemeGroup } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";

const GROUP_KEYS: Record<ThemeGroup, string> = {
  light: "WORKBENCH.THEMES_LIGHT",
  dark: "WORKBENCH.THEMES_DARK",
  contrast: "WORKBENCH.THEMES_CONTRAST",
};
const GROUPS: ThemeGroup[] = ["light", "dark", "contrast"];

/** "You · Theme": the workbench colors, the same choices as the editor's color theme picker. Only this person sees them. */
export const ThemeSection = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { applied, followSystem } = useWorkbenchTheme();
  const update = useWorkbenchPrefs((state) => state.update);

  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.THEME")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.THEME_HINT")}</p>
      {GROUPS.map((group) => (
        <section key={group} className="se-field" aria-label={t(GROUP_KEYS[group])}>
          <h3 className="se-label">{t(GROUP_KEYS[group])}</h3>
          <div className="flex max-w-md flex-col">
            {THEMES.filter((theme) => theme.group === group).map((theme) => (
              <button
                key={theme.id}
                type="button"
                className="se-menu-item"
                aria-pressed={theme.id === applied}
                onClick={() => update({ theme: theme.id, followSystem: false })}
              >
                <span className="wb-swatch" aria-hidden="true">
                  {theme.swatch.map((color) => (
                    <i key={color} style={{ background: color }} />
                  ))}
                </span>
                <span className="se-menu-label">{theme.label}</span>
                {theme.noteKey && <span className="se-hint">{t(theme.noteKey)}</span>}
                {theme.id === applied && <Check size={14} aria-label={t("WORKBENCH.THEME_CURRENT")} />}
              </button>
            ))}
          </div>
        </section>
      ))}
      <div className="se-row">
        <button type="button" role="switch" className="wb-toggle" aria-checked={followSystem} aria-label={t("WORKBENCH.FOLLOW_SYSTEM")} onClick={() => update({ followSystem: !followSystem })} />
        <span className="flex flex-col">
          <span>{t("WORKBENCH.FOLLOW_SYSTEM")}</span>
          <span className="se-hint">{t("WORKBENCH.FOLLOW_SYSTEM_HINT")}</span>
        </span>
      </div>
    </div>
  );
};
