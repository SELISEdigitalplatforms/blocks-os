import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { registerSettingsEditor } from "@/modules/logic/function-app/components/settings-editor/register-settings-editor";
import { HOME_PAGE, useSettingsNav } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";

const settingsTabs = () => useEditorStore.getState().layout.groups.flatMap((group) => group.tabs).filter((tab) => tab.kind === "settings");

describe("functions.openSettings", () => {
  let remove: () => void;
  beforeEach(() => {
    useEditorStore.getState().reset();
    useSettingsNav.setState({ page: { kind: "project", page: "packages" } });
    remove = registerSettingsEditor();
  });
  afterEach(() => remove());

  it("NoArgument_OpensTheOneSettingsTabAtHome", () => {
    runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS);

    expect(settingsTabs()).toHaveLength(1);
    expect(activeTab(useEditorStore.getState().layout)).toMatchObject({ kind: "settings", target: "@settings" });
    expect(useSettingsNav.getState().page).toEqual(HOME_PAGE);
  });

  it("AFunctionFile_OpensThatFunctionDirectly_AndReusesTheTab", () => {
    runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS);
    runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, "functions/create-order.ts");

    expect(useSettingsNav.getState().page).toEqual({ kind: "function", functionId: "create-order", section: "trigger" });
    expect(settingsTabs()).toHaveLength(1);

    runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, { functionId: "ship" });
    expect(useSettingsNav.getState().page).toMatchObject({ kind: "function", functionId: "ship" });
    expect(settingsTabs()).toHaveLength(1);
  });

  it("TheGearAfterAFunction_GoesBackHome_InTheSameTab", () => {
    runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, "functions/create-order.ts");
    runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS);

    expect(useSettingsNav.getState().page).toEqual(HOME_PAGE);
    expect(settingsTabs()).toHaveLength(1);
  });

  it.each(["lib/helpers.ts", "init.ts", "package.json"])("NonFunctionFile_%s_OpensHome", (path) => {
    useSettingsNav.setState({ page: { kind: "function", functionId: "x", section: "uses" } });

    runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, path);

    expect(useSettingsNav.getState().page).toEqual(HOME_PAGE);
    expect(settingsTabs().map((tab) => tab.target)).toEqual(["@settings"]);
  });

  it("AMiddlewareFile_KeepsItsOwnSettingsTab", () => {
    runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, "middleware/auth.ts");

    expect(settingsTabs().map((tab) => tab.target)).toEqual(["middleware/auth.ts"]);
  });
});
