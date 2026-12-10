import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const CREATE_ORDER = vi.hoisted(() => "create-order");

const files = vi.hoisted(() => {
  const entry = (id: string) => ({
    id,
    name: id,
    visibility: "private",
    triggers: [],
    routes: [],
    tags: [],
    skipMiddleware: [],
  });
  return {
    snapshot: new Map<string, string>([
      [`functions/${CREATE_ORDER}.ts`, ""],
      [
        `.blocks/functions/${CREATE_ORDER}.json`,
        JSON.stringify({ routes: [{ method: "POST", path: "/orders" }] }),
      ],
      [
        ".blocks/functions/nightly.json",
        JSON.stringify({
          triggers: ["schedule"],
          schedules: [{ cron: "0 2 * * *" }],
          visibility: "public",
        }),
      ],
      [
        ".blocks/functions/on-signup.json",
        JSON.stringify({
          triggers: ["action"],
          actions: ["user.created"],
          access: { resource: "fn::signup::call" },
        }),
      ],
    ]),
    functions: [CREATE_ORDER, "nightly", "on-signup"].map(entry),
  };
});

vi.mock("@/modules/logic/function-app/hooks/use-app-model", () => ({
  useAppModel: () => ({
    snapshot: files.snapshot,
    functions: files.functions,
    isLoading: false,
    isError: false,
    refetch: vi.fn(),
  }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-function-app-settings", () => ({
  useFunctionAppSettings: () => ({ data: { pausedFunctions: ["nightly"] } }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-project-config", () => ({
  useProjectConfig: () => ({ notSetFor: (id: string) => (id === CREATE_ORDER ? 2 : 0) }),
}));

import { AllFunctionsSection } from "@/modules/logic/function-app/components/settings-editor/sections/all-functions-section";
import {
  HOME_PAGE,
  useSettingsNav,
} from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";

const rowOf = (name: string) => screen.getByRole("button", { name: `Open settings of ${name}` });

describe("AllFunctionsSection", () => {
  beforeEach(() => useSettingsNav.setState({ page: HOME_PAGE }));

  it("ShowsTriggerWhoCanCallAndStatusOfEachFunction", () => {
    renderWithProviders(<AllFunctionsSection />);

    expect(within(rowOf(CREATE_ORDER)).getByText("POST /orders")).toBeInTheDocument();
    expect(within(rowOf(CREATE_ORDER)).getByText("Signed-in users")).toBeInTheDocument();
    expect(within(rowOf(CREATE_ORDER)).getByText("2 not set")).toBeInTheDocument();
    expect(within(rowOf("nightly")).getByText("Schedule 0 2 * * *")).toBeInTheDocument();
    expect(within(rowOf("nightly")).getByText("Public")).toBeInTheDocument();
    expect(within(rowOf("nightly")).getByText("Paused")).toBeInTheDocument();
    expect(within(rowOf("on-signup")).getByText("Action user.created")).toBeInTheDocument();
    expect(within(rowOf("on-signup")).getByText(/Permission/)).toHaveTextContent(
      "fn::signup::call",
    );
    expect(within(rowOf("on-signup")).getByText("Ready")).toBeInTheDocument();
  });

  it("FilterNarrowsTheList_AndSaysWhenNothingMatches", () => {
    renderWithProviders(<AllFunctionsSection />);
    const filter = screen.getByRole("searchbox", { name: "Filter functions" });

    fireEvent.change(filter, { target: { value: "night" } });
    expect(
      screen.queryByRole("button", { name: `Open settings of ${CREATE_ORDER}` }),
    ).not.toBeInTheDocument();
    expect(rowOf("nightly")).toBeInTheDocument();

    fireEvent.change(filter, { target: { value: "zzz" } });
    expect(screen.getByText("Nothing matches.")).toBeInTheDocument();
  });

  it("ClickingAFunction_OpensItsSettings", () => {
    renderWithProviders(<AllFunctionsSection />);

    fireEvent.click(rowOf(CREATE_ORDER));

    expect(useSettingsNav.getState().page).toEqual({
      kind: "function",
      functionId: CREATE_ORDER,
      section: "trigger",
    });
  });
});
