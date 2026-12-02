import { describe, expect, it } from "vitest";
import { effectiveTheme, monacoThemeData, themeById, themeCssVars, THEMES } from "@/modules/logic/function-app/components/workbench/state/themes";

describe("workbench themes", () => {
  it("FollowSystem_UsesDarkPlusInDarkMode_AndLightPlusByDay", () => {
    expect(effectiveTheme("monokai", true, true)).toBe("dark");
    expect(effectiveTheme("monokai", true, false)).toBe("light");
  });

  it("FollowSystemOff_KeepsTheChosenTheme", () => {
    expect(effectiveTheme("monokai", false, false)).toBe("monokai");
  });

  it("EveryTheme_SetsTheSameCssVariables_SoNoPartKeepsTheOldThemesColor", () => {
    const names = Object.keys(themeCssVars(THEMES[0])).sort((a, b) => a.localeCompare(b));
    THEMES.forEach((theme) => expect(Object.keys(themeCssVars(theme)).sort((a, b) => a.localeCompare(b))).toEqual(names));
    expect(names).toContain("--vs-tab-act-fg");
  });

  it("EditorBackground_MatchesTheWorkbench", () => {
    THEMES.forEach((theme) => expect(monacoThemeData(theme).colors["editor.background"]).toBe(theme.colors.bg));
  });

  it("HighContrastThemes_UseMonacosHighContrastBase", () => {
    expect(themeById("hcd").monacoBase).toBe("hc-black");
    expect(themeById("hcl").monacoBase).toBe("hc-light");
  });
});
