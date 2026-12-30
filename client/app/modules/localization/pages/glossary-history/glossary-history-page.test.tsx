import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { matchRoutes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { featureForPage } from "@/lib/feature-access/page-features";
import { renderWithProviders } from "@/modules/localization/test-utils/render";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import type {
  IGlossaryHistoryEntry,
  IGlossaryHistoryResponse,
} from "@/modules/localization/models/glossary-history";
import useIsMobile from "@/modules/localization/hooks/use-is-mobile";
import { routes } from "@/modules/localization/routes";
import { GlossaryHistoryPage } from "./glossary-history-page";

const navigate = vi.fn();

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
  useScopedPath: () => (path: string) => `/scoped/${path}`,
}));
vi.mock("react-router", async (importOriginal) => ({
  ...(await importOriginal<typeof import("react-router")>()),
  useNavigate: () => navigate,
}));
vi.mock("@/components/breadcrumb/breadcrumb", () => ({
  default: ({ customTitles }: { customTitles: Record<string, string | null> }) => (
    <nav aria-label="breadcrumb">
      {customTitles["/app/services/glossary"]} › {customTitles["/app/services/glossary/history"]}
    </nav>
  ),
}));
vi.mock("@/modules/localization/hooks/use-is-mobile", () => ({ default: vi.fn(() => false) }));
vi.mock("@/modules/localization/services/language-manager.service", () => ({
  languageManagerService: {
    getGlossaryHistory: vi.fn(),
    getGlossariesByIds: vi.fn(),
    fetchBlocksLanguages: vi.fn(),
    fetchBlocksLanguageModules: vi.fn(),
    fetchGlossaries: vi.fn(),
    restoreGlossaryVersion: vi.fn(),
  },
}));

const svc = vi.mocked(languageManagerService);

const entry = (overrides: Partial<IGlossaryHistoryEntry> = {}): IGlossaryHistoryEntry => ({
  itemId: "h1",
  glossaryId: "g1",
  glossaryName: "Workspace",
  action: "updated",
  source: "save",
  operationId: "op",
  userId: "u1",
  userName: "Dana Rai",
  createDate: "2026-12-12T09:41:00Z",
  versionBefore: 1,
  versionAfter: 2,
  moduleId: null,
  restoredFromId: null,
  affectedKeyCount: null,
  isRestorable: true,
  changes: [{ field: "name", before: ["Work place"], after: ["Workspace"] }],
  ...overrides,
});

const page = (
  items: IGlossaryHistoryEntry[],
  totalCount = items.length,
): IGlossaryHistoryResponse => ({
  totalCount,
  items,
  lastApproval: null,
});

/** A live term, a deleted one (Example 5), an import and a module tagging (H14). */
const projectPage = () =>
  page([
    entry({ itemId: "h4", glossaryId: "g1", glossaryName: "Workspace" }),
    entry({
      itemId: "h3",
      glossaryId: "g-old",
      glossaryName: "Old term",
      action: "deleted",
      source: "delete",
      versionAfter: null,
      isRestorable: false,
      changes: [{ field: "name", before: ["Old term"], after: [] }],
    }),
    entry({ itemId: "h2", glossaryId: "g2", glossaryName: "Invoice", source: "import" }),
    entry({
      itemId: "h1",
      glossaryId: "g1",
      action: "moduleAdded",
      source: "moduleTagging",
      moduleId: "m1",
      changes: [{ field: "modules", before: [], after: ["m1"] }],
    }),
  ]);

const renderPage = () =>
  renderWithProviders(<GlossaryHistoryPage />, { route: "/app/p1/services/glossary/history" });

const rowFor = (name: string) => screen.getAllByText(name)[0].closest("tr") as HTMLElement;

describe("GlossaryHistoryPage (SPEC41)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(useIsMobile).mockReturnValue(false);
    svc.getGlossaryHistory.mockResolvedValue(projectPage());
    svc.getGlossariesByIds.mockResolvedValue({
      items: [
        { itemId: "g1", name: "Workspace" },
        { itemId: "g2", name: "Invoice" },
      ],
    } as never);
    svc.fetchBlocksLanguages.mockResolvedValue([] as never);
    svc.fetchBlocksLanguageModules.mockResolvedValue([
      { itemId: "m1", moduleName: "Checkout" },
    ] as never);
  });

  it("H10: shows the breadcrumb Glossary › History and the project's entries", async () => {
    renderPage();
    expect(screen.getByRole("navigation", { name: "breadcrumb" })).toHaveTextContent(
      "Glossary › History",
    );
    expect(screen.getByRole("heading", { name: "Glossary history" })).toBeInTheDocument();
    expect(await screen.findByText("Old term")).toBeInTheDocument();
    expect(svc.getGlossaryHistory).toHaveBeenCalledWith({ pageNumber: 0, pageSize: 20 });
  });

  it("C11: resolves the page's terms with one GetByIds of its unique ids and never loads all glossaries", async () => {
    renderPage();
    await screen.findByText("Old term");
    await waitFor(() => expect(svc.getGlossariesByIds).toHaveBeenCalledTimes(1));
    const ids = svc.getGlossariesByIds.mock.calls[0][0].itemIds;
    expect([...ids].sort()).toEqual(["g-old", "g1", "g2"]);
    expect(ids.length).toBeLessThanOrEqual(50);
    expect(svc.fetchGlossaries).not.toHaveBeenCalled();
  });

  it("C11: a page of 50 entries still makes a single GetByIds call", async () => {
    const fifty = Array.from({ length: 50 }, (_, index) =>
      entry({ itemId: `h${index}`, glossaryId: `g${index}`, glossaryName: `Term ${index}` }),
    );
    svc.getGlossaryHistory.mockResolvedValue(page(fifty, 120));
    renderPage();
    await screen.findByText("Term 0");
    await waitFor(() => expect(svc.getGlossariesByIds).toHaveBeenCalledTimes(1));
    expect(svc.getGlossariesByIds.mock.calls[0][0].itemIds).toHaveLength(50);
  });

  it("H11: an existing term is a link to its page and Enter on its row opens it", async () => {
    renderPage();
    const link = await screen.findByRole("link", { name: "Invoice" });
    expect(link).toHaveAttribute("href", "/scoped/services/glossary/g2");

    const row = rowFor("Invoice");
    expect(row).toHaveAttribute("tabindex", "0");
    row.focus();
    fireEvent.keyDown(row, { key: "Enter" });
    expect(navigate).toHaveBeenCalledWith("/scoped/services/glossary/g2");
  });

  it("H12 / Example 5: a deleted term is plain text with a Deleted badge; Enter does nothing; its changes show the last values", async () => {
    const user = userEvent.setup();
    renderPage();
    await waitFor(() =>
      expect(screen.getByText("Deleted", { selector: ".inline-flex *" })).toBeInTheDocument(),
    );
    const row = rowFor("Old term");
    expect(within(row).queryByRole("link")).toBeNull();
    fireEvent.keyDown(row, { key: "Enter" });
    expect(navigate).not.toHaveBeenCalled();

    await user.click(within(row).getByRole("button", { name: "View changes" }));
    const dialog = await screen.findByRole("dialog");
    const nameRow = within(dialog).getByRole("cell", { name: "Name" }).closest("tr") as HTMLElement;
    const [, before, after] = within(nameRow).getAllByRole("cell");
    expect(within(before).getByText("Old term")).toBeInTheDocument();
    expect(within(after).getByText("empty")).toBeInTheDocument();
  });

  it("Example 5: the project page offers no Restore anywhere", async () => {
    renderPage();
    await screen.findByText("Old term");
    expect(screen.queryByRole("button", { name: /Restore/ })).toBeNull();
  });

  it("H13: choosing actions refetches with them from page 0", async () => {
    const user = userEvent.setup();
    renderPage();
    await screen.findByText("Old term");

    await user.click(screen.getByRole("button", { name: /Action: All actions/ }));
    await user.click(await screen.findByRole("menuitemcheckbox", { name: "Deleted" }));

    await waitFor(() =>
      expect(svc.getGlossaryHistory).toHaveBeenLastCalledWith({
        pageNumber: 0,
        pageSize: 20,
        actions: ["deleted"],
      }),
    );
  });

  it("H14: an import and a module tagging are shown in the row", async () => {
    renderPage();
    expect(await screen.findByText("Edited (import)")).toBeInTheDocument();
    expect(await screen.findByText("Added to module Checkout")).toBeInTheDocument();
    expect(within(rowFor("Invoice")).getByText("Import")).toBeInTheDocument();
  });

  it("C13: under md the entries are stacked cards, not a table", async () => {
    vi.mocked(useIsMobile).mockReturnValue(true);
    renderPage();
    const list = await screen.findByRole("list", { name: "Glossary changes" });
    expect(within(list).getAllByRole("listitem")).toHaveLength(4);
    expect(screen.queryByRole("table")).toBeNull();
    within(list)
      .getAllByRole("button", { name: "View changes" })
      .forEach((button) => expect(button).toHaveClass("w-full"));
  });

  it("C6: a failed request shows an inline error with Retry", async () => {
    const user = userEvent.setup();
    svc.getGlossaryHistory.mockRejectedValueOnce(new Error("boom"));
    renderPage();
    const alert = await screen.findByRole("alert");
    await user.click(within(alert).getByRole("button", { name: "Retry" }));
    expect(await screen.findByText("Old term")).toBeInTheDocument();
  });

  it("shows the empty text when nothing was recorded", async () => {
    svc.getGlossaryHistory.mockResolvedValue(page([]));
    renderPage();
    expect(
      await screen.findByText("No changes recorded yet. Changes made from now on appear here."),
    ).toBeInTheDocument();
  });
});

describe("glossary history route (SPEC41 C14)", () => {
  it("is declared before services/glossary/:glossaryId", () => {
    const paths = routes.map((route) => route.path);
    expect(paths.indexOf("services/glossary/history")).toBeGreaterThan(-1);
    expect(paths.indexOf("services/glossary/history")).toBeLessThan(
      paths.indexOf("services/glossary/:glossaryId"),
    );
  });

  it("never treats history as a glossary id", () => {
    const matched = matchRoutes(routes, "/services/glossary/history");
    expect(matched?.[0].route.path).toBe("services/glossary/history");
    expect(matched?.[0].params.glossaryId).toBeUndefined();
    expect(matchRoutes(routes, "/services/glossary/g1")?.[0].params.glossaryId).toBe("g1");
  });

  it("belongs to the glossary feature", () => {
    expect(featureForPage("services/glossary/history")).toBe("glossary");
  });
});
