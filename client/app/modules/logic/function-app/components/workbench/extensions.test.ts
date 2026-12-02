import { afterEach, describe, expect, it, vi } from "vitest";
import {
  openSettingsTab,
  registerCommand,
  runCommand,
} from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";

const COMMAND = "test.command";
const removers: (() => void)[] = [];

afterEach(() => {
  removers.splice(0).forEach((remove) => remove());
  useEditorStore.getState().reset();
});

describe("workbench extension points", () => {
  it("FeatureEntry_BeatsTheShellFallback_WhicheverRegistersFirst", () => {
    const feature = vi.fn();
    const shell = vi.fn();
    removers.push(registerCommand(COMMAND, feature), registerCommand(COMMAND, shell, { fallback: true }));
    runCommand(COMMAND);
    expect(feature).toHaveBeenCalled();
    expect(shell).not.toHaveBeenCalled();
  });

  it("RemovingTheFeatureEntry_BringsTheFallbackBack", () => {
    const shell = vi.fn();
    removers.push(registerCommand(COMMAND, shell, { fallback: true }));
    registerCommand(COMMAND, vi.fn())();
    runCommand(COMMAND);
    expect(shell).toHaveBeenCalled();
  });

  it("UnknownCommand_ReportsFalse_InsteadOfThrowing", () => {
    expect(runCommand("test.missing")).toBe(false);
  });

  it("OpenSettingsTab_OpensASettingsTabForTheTarget", () => {
    openSettingsTab("functions/orders/create-order.ts");
    expect(activeTab(useEditorStore.getState().layout)).toMatchObject({ kind: "settings", target: "functions/orders/create-order.ts" });
  });
});
