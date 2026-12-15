import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { WorkspaceFileStatus } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
// The Function BE and gateway call services: the same mock answers them.
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({
  get functionBeService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/function-call.service", () => ({
  get functionCallService() {
    return service.current;
  },
}));
vi.mock("@monaco-editor/react", () => ({
  default: () => <div data-testid="monaco" />,
  DiffEditor: () => null,
  loader: { __getMonacoInstance: () => null, init: () => Object.assign(new Promise(() => undefined), { cancel: () => undefined }) },
}));

import { FunctionsPage } from "@/modules/logic/function-app/pages/functions-page/functions-page";
import { EXAMPLES } from "@/modules/logic/function-app/constants/guide-examples";
import { CTX_GROUPS } from "@/modules/logic/function-app/constants/guide-reference";
import { GUIDE_STEPS } from "@/modules/logic/function-app/constants/guide-steps";

const FUNCTION_FILE = "functions/create-order.ts";
const SETTINGS_FILE = ".blocks/functions/create-order.json";

const files = (list: [string, WorkspaceFileStatus][]) => list.map(([path, status]) => ({ path, hash: path, size: 1, status }));

const renderPage = async () => {
  renderWithProviders(
    <MemoryRouter>
      <FunctionsPage />
    </MemoryRouter>,
  );
  const guide = await screen.findByRole("button", { name: /^Guide$/ });
  // The side bar view is remembered between tests, and clicking the open view again hides it (VS Code style).
  if (!screen.queryByRole("searchbox", { name: /Search the guide/i })) fireEvent.click(guide);
  return screen.findByRole("searchbox", { name: /Search the guide/i });
};

const sideBar = () => screen.getByRole("searchbox", { name: /Search the guide/i }).closest(".wbx-side") as HTMLElement;
const editorArea = () => document.querySelector(".wb-group") as HTMLElement;

describe("Guide side bar opens its pages", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture());
    service.current.getFile.mockResolvedValue({ path: FUNCTION_FILE, hash: "h", content: "export default async function handler() {}" });
    service.current.getWorkspace.mockResolvedValue(workspaceFixture({ files: files([[FUNCTION_FILE, "added"], [SETTINGS_FILE, "added"]]) }));
  });

  it.each(GUIDE_STEPS.map((step) => [step.title]))("Step %s_OpensTheGetStartedPage", async (title) => {
    await renderPage();
    fireEvent.click(within(sideBar()).getByRole("button", { name: title }));
    expect(await within(editorArea()).findByRole("heading", { level: 1 })).toBeVisible();
    expect(within(editorArea()).queryByRole("alert")).toBeNull();
  });

  it.each(CTX_GROUPS.map((group) => [group.title]))("Reference group %s_OpensTheCtxReference", async (title) => {
    await renderPage();
    fireEvent.click(within(sideBar()).getByRole("button", { name: title }));
    expect(await within(editorArea()).findByRole("searchbox")).toBeVisible();
    expect(within(editorArea()).queryByRole("alert")).toBeNull();
  });

  it.each(EXAMPLES.map((example) => [example.title]))("Example %s_OpensItsPreview", async (title) => {
    await renderPage();
    fireEvent.click(within(sideBar()).getByRole("button", { name: title }));
    expect(await within(editorArea()).findByTestId("monaco")).toBeInTheDocument();
    expect(within(editorArea()).queryByRole("alert")).toBeNull();
  });

  it("BrowseAll_OpensTheExamplesPage", async () => {
    await renderPage();
    fireEvent.click(within(sideBar()).getByRole("button", { name: /Browse all/i }));
    expect(await within(editorArea()).findByRole("heading", { level: 1 })).toBeVisible();
    expect(within(editorArea()).queryByRole("alert")).toBeNull();
  });
});
