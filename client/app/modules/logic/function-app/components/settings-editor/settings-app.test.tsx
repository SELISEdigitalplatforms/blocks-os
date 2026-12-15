import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

vi.mock("@/modules/logic/function-app/hooks/use-app-model", () => ({ useAppModel: () => ({ functions: [{ id: "a" }, { id: "b" }, { id: "c" }] }) }));
vi.mock("@/modules/logic/function-app/hooks/use-project-config", () => ({
  useProjectConfig: () => ({ missingConfig: [{ name: "X" }], missingSecrets: [{ name: "Y" }] }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-package-list", () => ({
  usePackageList: () => ({ packages: { zod: "1" }, snapshot: new Map([["functions/a.ts", 'import pg from "pg"; import z from "zod";']]) }),
}));
vi.mock("@/modules/logic/function-app/components/settings-editor/sections/config-section", () => ({ ConfigSection: () => <div>config page</div> }));
vi.mock("@/modules/logic/function-app/components/settings-editor/sections/packages-section", () => ({ PackagesSection: () => <div>packages page</div> }));
vi.mock("@/modules/logic/function-app/components/settings-editor/sections/all-functions-section", () => ({ AllFunctionsSection: () => <div>all functions page</div> }));

import { ProjectSettings } from "@/modules/logic/function-app/components/settings-editor/settings-app";
import { HOME_PAGE, useSettingsNav } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import { registerCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";

const menu = () => screen.getByRole("navigation", { name: "Settings" });

describe("ProjectSettings", () => {
  const removers: Array<() => void> = [];
  beforeEach(() => useSettingsNav.setState({ page: HOME_PAGE }));
  afterEach(() => removers.splice(0).forEach((remove) => remove()));

  it("HomeIsConfigAndSecrets_WithThreeGroupsAndTheirNotes", () => {
    renderWithProviders(<ProjectSettings />);

    expect(screen.getByText("config page")).toBeInTheDocument();
    const project = within(menu()).getByRole("group", { name: "Project" });
    expect(within(project).getByText("all functions")).toBeInTheDocument();
    // `label` is one of the literal menu labels listed on this line (no regex syntax).
    // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
    ["Config & secrets", "Packages", "Limits & plan"].forEach((label) => expect(within(project).getByRole("button", { name: new RegExp(label) })).toBeInTheDocument());
    expect(within(within(menu()).getByRole("group", { name: "Functions" })).getByRole("button", { name: /All functions/ })).toHaveTextContent("3");
    const you = within(menu()).getByRole("group", { name: "You" });
    expect(within(you).getByText("only you")).toBeInTheDocument();
    expect(within(you).getByRole("button", { name: /Theme/ })).toBeInTheDocument();
  });

  it("ItemStatuses_NotSetAndMissingPackages", () => {
    renderWithProviders(<ProjectSettings />);

    expect(within(menu()).getByRole("button", { name: /Config & secrets/ })).toHaveTextContent("2 not set");
    expect(within(menu()).getByRole("button", { name: /Packages/ })).toHaveTextContent("1 missing");
  });

  it("BreadcrumbFollowsThePage", () => {
    renderWithProviders(<ProjectSettings />);
    const crumbs = screen.getByRole("navigation", { name: "File path" });

    expect(crumbs).toHaveTextContent("SettingsProjectConfig & secrets");
    fireEvent.click(within(menu()).getByRole("button", { name: /Packages/ }));
    expect(screen.getByText("packages page")).toBeInTheDocument();
    expect(crumbs).toHaveTextContent("SettingsProjectPackages");
    fireEvent.click(within(menu()).getByRole("button", { name: /All functions/ }));
    expect(screen.getByText("all functions page")).toBeInTheDocument();
    expect(crumbs).toHaveTextContent("SettingsFunctions");
  });

  it("LiveLogs_IsNoLongerASettingsPage_ItIsTheLogsTool", () => {
    const show = vi.fn();
    removers.push(registerCommand(WORKBENCH_COMMANDS.OPEN_TOOL, show));
    renderWithProviders(<ProjectSettings />);

    expect(within(menu()).queryByRole("button", { name: /Live logs/ })).not.toBeInTheDocument();
    fireEvent.change(screen.getByRole("searchbox", { name: "Search settings" }), { target: { value: "logs" } });
    expect(within(menu()).queryByRole("button", { name: /logs/i })).not.toBeInTheDocument();
    expect(show).not.toHaveBeenCalled();
  });

  it("Theme_ShowsThePickerChoices_AndPicksOne", () => {
    renderWithProviders(<ProjectSettings />);

    fireEvent.click(within(menu()).getByRole("button", { name: /Theme/ }));
    fireEvent.click(screen.getByRole("button", { name: /Monokai/ }));

    expect(useWorkbenchPrefs.getState().prefs.theme).toBe("monokai");
    expect(within(menu()).getByRole("button", { name: /Theme/ })).toHaveTextContent("Monokai");
  });

  it("Search_FindsAnItemAcrossGroups", () => {
    renderWithProviders(<ProjectSettings />);

    fireEvent.change(screen.getByRole("searchbox", { name: "Search settings" }), { target: { value: "npm" } });

    expect(screen.getByText("packages page")).toBeInTheDocument();
    expect(within(menu()).queryByRole("button", { name: /Theme/ })).not.toBeInTheDocument();
  });
});
