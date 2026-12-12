import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, screen } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const state = vi.hoisted(() => ({
  deployedCommitId: null as string | null,
  tenant: undefined as string | undefined,
  changes: 0,
}));

vi.mock("@/modules/logic/function-app/hooks/use-function-app-settings", () => ({
  useFunctionAppSettings: () => ({ data: { deployedCommitId: state.deployedCommitId } }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-deploys", () => ({
  useTenantStatus: () => ({ data: state.tenant ? { state: state.tenant } : undefined }),
}));
vi.mock("@/modules/logic/function-app/hooks/use-deploy-status", () => ({
  useVersionName: () => (commitId: string | null | undefined) => (commitId === "c12" ? "v12" : ""),
}));
vi.mock("@/modules/logic/function-app/hooks/use-workspace", () => ({
  useWorkspace: () => ({
    data: { files: Array.from({ length: state.changes }, (_, at) => ({ path: `functions/f${at}.ts`, status: "modified" })), conflicts: [] },
  }),
}));

import { ChangesStatusItem, LiveStatusItem, ProblemsStatusItem } from "@/modules/logic/function-app/components/workbench/builtins/status-items";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { useEditorStatus } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { EXPLORER_VIEW, useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";

const sideShows = (view: string) => {
  expect(useWorkbenchUi.getState().activeView).toBe(view);
  expect(useWorkbenchPrefs.getState().prefs.sideCollapsed).toBe(false);
};

describe("Status bar items", () => {
  beforeEach(() => {
    Object.assign(state, { deployedCommitId: null, tenant: undefined, changes: 0 });
    act(() => {
      useWorkbenchUi.setState({ activeView: EXPLORER_VIEW, narrow: false });
      useWorkbenchPrefs.getState().update({ sideCollapsed: true });
    });
  });

  it("Live_ShowsTheLiveVersion_AndOpensChanges", () => {
    state.deployedCommitId = "c12";
    state.tenant = "running";
    renderWithProviders(<LiveStatusItem />);
    fireEvent.click(screen.getByRole("button", { name: "Live · v12" }));
    sideShows("scm");
  });

  it("Live_SaysPaused_WhenTheAppIsPaused", () => {
    state.deployedCommitId = "c12";
    state.tenant = "paused";
    renderWithProviders(<LiveStatusItem />);
    expect(screen.getByRole("button", { name: "Paused · v12" })).toBeInTheDocument();
  });

  it("Live_SaysNotDeployed_BeforeTheFirstDeploy_WithoutADot", () => {
    const { container } = renderWithProviders(<LiveStatusItem />);
    expect(screen.getByRole("button", { name: "Not deployed" })).toBeInTheDocument();
    expect(container.querySelector(".wb-live-dot")).toBeNull();
  });

  it("Changes_CountsChangesNotDeployed_AndOpensChanges", () => {
    state.changes = 3;
    renderWithProviders(<ChangesStatusItem />);
    fireEvent.click(screen.getByRole("button", { name: "3 changes not deployed" }));
    sideShows("scm");
  });

  it("Changes_IsHidden_WhenNothingChanged", () => {
    const { container } = renderWithProviders(<ChangesStatusItem />);
    expect(container).toBeEmptyDOMElement();
  });

  it("Problems_OpensTheProblemsView", () => {
    act(() => useEditorStatus.getState().setProblems("functions/a.ts", { errors: 2, warnings: 1 }));
    renderWithProviders(<ProblemsStatusItem />);
    fireEvent.click(screen.getByRole("button", { name: "2 errors, 1 warnings" }));
    sideShows("problems");
    act(() => useEditorStatus.getState().forget("functions/a.ts"));
  });
});
