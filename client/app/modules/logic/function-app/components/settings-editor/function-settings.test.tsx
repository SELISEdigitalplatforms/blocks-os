import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const IDS = vi.hoisted(() => ({ mail: "send-mail", order: "create-order" }));
const SEND_MAIL = IDS.mail;
const SETTINGS_NAV = "Settings";

const model = vi.hoisted(() => {
  const entry = (id: string) => ({ id, name: id, visibility: "private", triggers: ["http"], routes: [], tags: [], skipMiddleware: [] });
  return { functions: [entry(IDS.mail), entry(IDS.order)] };
});

vi.mock("@/modules/logic/function-app/hooks/use-app-model", () => ({
  useAppModel: () => ({ workspace: undefined, snapshot: new Map(), functions: model.functions, activeMiddleware: [] }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-function-app-settings", () => ({ useFunctionAppSettings: () => ({ data: { pausedFunctions: [] } }) }));
vi.mock("@/modules/logic/function-app/hooks/use-package-list", () => ({ usePackageList: () => ({ packages: {}, isLoading: false }) }));
vi.mock("@/modules/logic/function-app/components/settings-editor/hooks/use-auto-saved-settings", () => ({
  useAutoSavedSettings: () => ({ value: {}, patch: vi.fn() }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-project-config", () => ({
  useProjectConfig: () => ({
    byFunction: new Map([[IDS.mail, { config: [{ name: "MAIL_HOST" }, { name: "MAIL_FROM" }], secrets: [], packages: [] }]]),
    notSetFor: (id: string) => (id === IDS.mail ? 1 : 0),
    configIsSet: (name: string) => name === "MAIL_HOST",
    secretIsSet: () => true,
    isError: false,
  }),
}));
vi.mock("@/modules/logic/function-app/components/settings-editor/sections/trigger-section", () => ({
  TriggerSection: () => <div>trigger section</div>,
}));

import { FunctionSettings } from "@/modules/logic/function-app/components/settings-editor/function-settings";
import { useSettingsNav } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";

describe("FunctionSettings", () => {
  beforeEach(() => {
    useSettingsNav.setState({ page: { kind: "function", functionId: SEND_MAIL, section: "trigger" } });
  });

  it("MenuHasTriggerMiddlewareUsesLimitsPause_AndNoProjectSections", () => {
    renderWithProviders(<FunctionSettings functionId={SEND_MAIL} />);
    const menu = screen.getByRole("navigation", { name: SETTINGS_NAV });

    // `label` is one of the literal menu labels listed on this line (no regex syntax).
    // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
    ["Trigger", "Middleware", "Uses", "Limits", "Pause"].forEach((label) => expect(within(menu).getByRole("button", { name: new RegExp(label) })).toBeInTheDocument());
    // `label` is one of the literal menu labels listed on this line (no regex syntax).
    // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
    ["Config & secrets", "Packages", "Live logs"].forEach((label) => expect(within(menu).queryByRole("button", { name: new RegExp(label) })).not.toBeInTheDocument());
    expect(screen.getByText("trigger section")).toBeInTheDocument();
  });

  // `notSet` once read `config` before its declaration, which threw on every render.
  it("CountsTheValuesNotSetOnTheUsesItem", () => {
    renderWithProviders(<FunctionSettings functionId={SEND_MAIL} />);

    expect(screen.getByText("1 not set")).toBeInTheDocument();
  });

  it("BreadcrumbReadsSettingsFunctionsNameSection", () => {
    renderWithProviders(<FunctionSettings functionId={SEND_MAIL} />);

    const crumbs = screen.getByRole("navigation", { name: "File path" });
    expect(crumbs).toHaveTextContent("SettingsFunctionssend-mailTrigger");
  });

  it("BackLink_GoesToAllFunctions_AndTheSwitcherListsEveryFunction", () => {
    renderWithProviders(<FunctionSettings functionId={SEND_MAIL} />);
    const switcher = screen.getByRole("combobox", { name: "Switch function" });

    expect(within(switcher).getAllByRole("option").map((option) => option.textContent)).toEqual([SEND_MAIL, IDS.order]);
    fireEvent.change(switcher, { target: { value: IDS.order } });
    expect(useSettingsNav.getState().page).toEqual({ kind: "function", functionId: IDS.order, section: "trigger" });

    fireEvent.click(screen.getByRole("button", { name: "All functions" }));
    expect(useSettingsNav.getState().page).toEqual({ kind: "functions" });
  });

  it("SelectingUses_ShowsWhatTheFunctionReads", () => {
    renderWithProviders(<FunctionSettings functionId={SEND_MAIL} />);

    fireEvent.click(within(screen.getByRole("navigation", { name: SETTINGS_NAV })).getByRole("button", { name: /Uses/ }));

    expect(useSettingsNav.getState().page).toMatchObject({ section: "uses" });
  });
});
