import { useEffect, useRef, useState, type KeyboardEvent } from "react";
import { Check } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { THEMES, type ThemeGroup, type ThemeId } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";

const GROUP_KEYS: Record<ThemeGroup, string> = {
  light: "WORKBENCH.THEMES_LIGHT",
  dark: "WORKBENCH.THEMES_DARK",
  contrast: "WORKBENCH.THEMES_CONTRAST",
};
const GROUPS: ThemeGroup[] = ["light", "dark", "contrast"];

/**
 * VS Code's "Color Theme" quick pick: ↑ ↓ preview a theme on the whole workbench, Enter keeps it, Escape goes back.
 * Picking a theme turns "Follow system theme" off.
 */
export const ThemePicker = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { applied, followSystem } = useWorkbenchTheme();
  const update = useWorkbenchPrefs((state) => state.update);
  const { setThemePickerOpen, setPreviewTheme } = useWorkbenchUi();
  const [filter, setFilter] = useState("");
  const [focused, setFocused] = useState<ThemeId>(applied);
  const input = useRef<HTMLInputElement>(null);
  const root = useRef<HTMLDialogElement>(null);
  const needle = filter.trim().toLowerCase();
  const shown = THEMES.filter((theme) => !needle || theme.label.toLowerCase().includes(needle));

  useEffect(() => {
    input.current?.focus();
    const outside = (event: PointerEvent) => {
      if (!root.current?.contains(event.target as Node)) setThemePickerOpen(false);
    };
    document.addEventListener("pointerdown", outside);
    return () => document.removeEventListener("pointerdown", outside);
  }, [setThemePickerOpen]);

  const close = () => setThemePickerOpen(false);
  const choose = (id: ThemeId) => {
    update({ theme: id, followSystem: false });
    close();
  };
  const focus = (id: ThemeId) => {
    setFocused(id);
    setPreviewTheme(id);
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Escape") {
      event.preventDefault();
      close();
      return;
    }
    if (event.key === "Enter") {
      event.preventDefault();
      if (shown.some((theme) => theme.id === focused)) choose(focused);
      return;
    }
    if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
    event.preventDefault();
    if (shown.length === 0) return;
    const at = shown.findIndex((theme) => theme.id === focused);
    const step = event.key === "ArrowDown" ? 1 : -1;
    focus(shown[(at + step + shown.length) % shown.length].id);
  };

  return (
    <dialog open ref={root} className="wb-quick-pick" aria-label={t("WORKBENCH.THEME_PICKER")} onKeyDown={onKeyDown}>
      <input
        ref={input}
        className="wb-input"
        value={filter}
        placeholder={t("WORKBENCH.THEME_PLACEHOLDER")}
        aria-label={t("WORKBENCH.THEME_PLACEHOLDER")}
        onChange={(event) => setFilter(event.target.value)}
      />
      {GROUPS.map((group) => {
        const items = shown.filter((theme) => theme.group === group);
        if (items.length === 0) return null;
        return (
          <div key={group}>
            <div className="wb-qp-group">{t(GROUP_KEYS[group])}</div>
            {items.map((theme) => (
              <button
                key={theme.id}
                type="button"
                className="wb-qp-item"
                data-focused={theme.id === focused}
                onMouseEnter={() => focus(theme.id)}
                onClick={() => choose(theme.id)}
              >
                <span className="wb-swatch" aria-hidden="true">
                  {theme.swatch.map((color) => (
                    <i key={color} style={{ background: color }} />
                  ))}
                </span>
                <span>{theme.label}</span>
                {theme.noteKey && <span className="wb-qp-note">{t(theme.noteKey)}</span>}
                {theme.id === applied && <Check className="ml-auto h-3.5 w-3.5" aria-label={t("WORKBENCH.THEME_CURRENT")} />}
              </button>
            ))}
          </div>
        );
      })}
      <div className="wb-qp-follow">
        <button
          type="button"
          role="switch"
          className="wb-toggle"
          aria-checked={followSystem}
          aria-label={t("WORKBENCH.FOLLOW_SYSTEM")}
          onClick={() => update({ followSystem: !followSystem })}
        />
        <span className="flex flex-col gap-px">
          <span>{t("WORKBENCH.FOLLOW_SYSTEM")}</span>
          <span className="wb-qp-note">{t("WORKBENCH.FOLLOW_SYSTEM_HINT")}</span>
        </span>
      </div>
    </dialog>
  );
};
