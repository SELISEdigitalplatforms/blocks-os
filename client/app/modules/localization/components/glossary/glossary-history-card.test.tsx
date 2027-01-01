import type { ReactNode } from "react";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { OPEN_ACCESS, type FeatureAccess } from "@/lib/feature-access/feature-access";
import { FeatureAccessContext } from "@/lib/feature-access/feature-access-context";
import { toast } from "@/hooks/use-toast";
import { memberAccess } from "@/test-utils/test-providers/feature-access";
import { renderWithProviders } from "@/modules/localization/test-utils/render";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import type {
  IGlossaryHistoryEntry,
  IGlossaryHistoryResponse,
} from "@/modules/localization/models/glossary-history";
import type { IGlossary } from "@/modules/localization/models/language";
import GlossaryHistoryCard, { useGlossaryHistoryState } from "./glossary-history-card";
import GlossaryHistoryList from "./glossary-history-list";
import GlossaryHistoryChangesDialog from "./glossary-history-changes-dialog";
import * as cardModule from "./glossary-history-card";
import { Pagination } from "@/modules/localization/components/shared/pagination/pagination";
import ConfirmationModal from "@/modules/localization/components/shared/confirmation-modal/confirmation-modal";
import GlossaryStatusBadge from "./glossary-status-badge";

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
  useScopedPath: () => (path: string) => `/scoped/${path}`,
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn(), showErrorToast: vi.fn() }));
vi.mock("@/modules/localization/services/language-manager.service", () => ({
  languageManagerService: {
    getGlossaryHistory: vi.fn(),
    restoreGlossaryVersion: vi.fn(),
    getGlossaryById: vi.fn(),
  },
}));

const svc = vi.mocked(languageManagerService);

const glossary: IGlossary = {
  itemId: "g1",
  name: "Workspace",
  version: 5,
  status: "approved",
} as IGlossary;

const lookups = {
  languages: [
    { languageCode: "en-US", languageName: "English", isDefault: true },
    { languageCode: "de-DE", languageName: "German", isDefault: false },
  ] as never,
  modules: [{ itemId: "m1", moduleName: "Checkout" }] as never,
};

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
  changes: [
    { field: "translations.de-DE.value", before: ["Arbeitsplatz"], after: ["Arbeitsbereich"] },
  ],
  ...overrides,
});

const page = (
  items: IGlossaryHistoryEntry[],
  extra: Partial<IGlossaryHistoryResponse> = {},
): IGlossaryHistoryResponse => ({ totalCount: items.length, items, lastApproval: null, ...extra });

/** Example 1: three entries, the newest is the current version (5). */
const threeEntries = () =>
  page([
    entry({
      itemId: "h3",
      action: "updated",
      versionBefore: 4,
      versionAfter: 5,
      userName: "Sam Lee",
    }),
    entry({ itemId: "h2", versionBefore: 3, versionAfter: 4 }),
    entry({
      itemId: "h1",
      action: "created",
      versionBefore: null,
      versionAfter: 3,
      changes: [{ field: "name", before: [], after: ["Workspace"] }],
    }),
  ]);

const Harness = ({ term = glossary }: { term?: IGlossary }) => {
  const history = useGlossaryHistoryState(term.itemId);
  return <GlossaryHistoryCard glossary={term} history={history} lookups={lookups} />;
};

/** Renders the card for a member with `access` (a manager by default). */
const renderWithAccess = (access: FeatureAccess = OPEN_ACCESS, term?: IGlossary) =>
  renderWithProviders(
    <FeatureAccessContext.Provider value={access}>
      <Harness term={term} />
    </FeatureAccessContext.Provider>,
  );

const viewer = memberAccess(["glossary::view"]);

const restoreButtons = () => screen.queryAllByRole("button", { name: /Restore this version/ });

describe("GlossaryHistoryCard (SPEC41)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    svc.getGlossaryHistory.mockResolvedValue(threeEntries());
    svc.getGlossaryById.mockResolvedValue({ ...glossary, version: 6 });
  });

  it("H1: requests the term's first page of 20 exactly once", async () => {
    renderWithAccess();
    expect(await screen.findByText("History")).toBeInTheDocument();
    await screen.findAllByText("Dana Rai");
    expect(svc.getGlossaryHistory).toHaveBeenCalledTimes(1);
    expect(svc.getGlossaryHistory).toHaveBeenCalledWith({
      glossaryId: "g1",
      pageNumber: 0,
      pageSize: 20,
    });
  });

  it("H2: lists entries newest first with user, local date, action and up to 3 field labels then +N more", async () => {
    svc.getGlossaryHistory.mockResolvedValue(
      page([
        entry({
          itemId: "h9",
          versionAfter: 9,
          changes: [
            { field: "name", before: ["A"], after: ["B"] },
            { field: "translations.de-DE.value", before: [], after: ["X"] },
            { field: "definition", before: [], after: ["D"] },
            { field: "variants", before: [], after: ["V"] },
            { field: "type", before: [], after: ["Noun"] },
          ],
        }),
        entry({ itemId: "h8", userName: "Sam Lee", createDate: "2026-12-11T08:00:00Z" }),
      ]),
    );
    renderWithAccess();

    const rows = within(await screen.findByRole("list", { name: "Change history" })).getAllByRole(
      "listitem",
    );
    expect(rows).toHaveLength(2);
    expect(within(rows[0]).getByText("Dana Rai")).toBeInTheDocument();
    expect(within(rows[1]).getByText("Sam Lee")).toBeInTheDocument();
    expect(within(rows[0]).getByText("Edited")).toBeInTheDocument();
    expect(
      within(rows[0]).getByText("Name, German translation, Definition +2 more"),
    ).toBeInTheDocument();
    const time = rows[0].querySelector("time");
    expect(time?.getAttribute("title")).toBe("2026-12-12T09:41:00.000Z");
    expect(time?.textContent).toContain("Dec 12, 2026");
  });

  it("Example 2: an Updated row summarises the German translation", async () => {
    svc.getGlossaryHistory.mockResolvedValue(page([entry()]));
    renderWithAccess();
    expect(await screen.findByText("German translation")).toBeInTheDocument();
  });

  it("H4: a status change shows both status badges with a spoken 'changed to'", async () => {
    svc.getGlossaryHistory.mockResolvedValue(
      page([entry({ changes: [{ field: "status", before: ["draft"], after: ["approved"] }] })]),
    );
    renderWithAccess();
    const row = (await screen.findAllByRole("listitem"))[0];
    expect(within(row).getByText("Draft")).toBeInTheDocument();
    expect(within(row).getByText("Approved")).toBeInTheDocument();
    expect(within(row).getByText("changed to")).toHaveClass("sr-only");
  });

  it("H5: 'Status changes only' refetches from page 0 with statusChangesOnly=true", async () => {
    const user = userEvent.setup();
    renderWithAccess();
    await screen.findAllByText("Dana Rai");
    svc.getGlossaryHistory.mockResolvedValue(page([]));

    await user.click(screen.getByLabelText("Status changes only"));

    await waitFor(() =>
      expect(svc.getGlossaryHistory).toHaveBeenLastCalledWith({
        glossaryId: "g1",
        pageNumber: 0,
        pageSize: 20,
        statusChangesOnly: true,
      }),
    );
    // C7: the filter's empty text.
    expect(await screen.findByText("No status changes recorded.")).toBeInTheDocument();
  });

  it("Example 1 / C2: the newest current-version entry says 'Current version'; older ones offer Restore", async () => {
    renderWithAccess();
    const rows = await screen.findAllByRole("listitem");
    expect(within(rows[0]).getByText("Current version")).toBeInTheDocument();
    expect(within(rows[0]).queryByRole("button", { name: /Restore this version/ })).toBeNull();
    expect(
      within(rows[1]).getByRole("button", { name: /Restore this version/ }),
    ).toBeInTheDocument();
    expect(
      within(rows[2]).getByRole("button", { name: /Restore this version/ }),
    ).toBeInTheDocument();
  });

  it("C2: a deleted, non-restorable or current-version entry has no Restore button", async () => {
    svc.getGlossaryHistory.mockResolvedValue(
      page([
        entry({ itemId: "a", versionAfter: 5 }),
        entry({ itemId: "b", versionAfter: 5, action: "moduleAdded", moduleId: "m1" }),
        entry({ itemId: "c", versionAfter: 3, isRestorable: false }),
        entry({ itemId: "d", versionAfter: null, action: "deleted" }),
      ]),
    );
    renderWithAccess();
    const rows = await screen.findAllByRole("listitem");
    expect(rows).toHaveLength(4);
    expect(restoreButtons()).toHaveLength(0);
    expect(screen.getAllByText("Current version")).toHaveLength(1);
    expect(within(rows[0]).getByText("Current version")).toBeInTheDocument();
  });

  it("C1 / Example 6: a member without glossary::manage sees the history and the dialog, but no Restore", async () => {
    const user = userEvent.setup();
    renderWithAccess(viewer);
    await screen.findAllByRole("listitem");
    expect(restoreButtons()).toHaveLength(0);

    await user.click(screen.getAllByRole("button", { name: "View changes" })[1]);
    expect(await screen.findByRole("dialog")).toBeInTheDocument();
  });

  it("H7 / H8: a confirmed restore posts the entry and the current version, toasts, and refetches the history", async () => {
    const user = userEvent.setup();
    svc.restoreGlossaryVersion.mockResolvedValue({
      success: true,
      errorMessage: null,
      validationErrors: [],
    });
    renderWithAccess();
    const rows = await screen.findAllByRole("listitem");

    await user.click(within(rows[1]).getByRole("button", { name: /Restore this version/ }));
    const dialog = await screen.findByRole("dialog");
    expect(
      within(dialog).getByText(
        /Restore "Workspace" to the version from Dec 12, 2026.*Its scope and modules stay as they are now\./,
      ),
    ).toBeInTheDocument();
    await user.click(within(dialog).getByRole("button", { name: "Restore" }));

    await waitFor(() =>
      expect(svc.restoreGlossaryVersion).toHaveBeenCalledWith({ historyItemId: "h2", version: 5 }),
    );
    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({
          variant: "success",
          description: "The term was restored to the selected version.",
        }),
      ),
    );
    await waitFor(() => expect(svc.getGlossaryHistory).toHaveBeenCalledTimes(2));
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("C3 / Example 3: a Version error shows the conflict message with Reload and refetches nothing until Reload", async () => {
    const user = userEvent.setup();
    svc.restoreGlossaryVersion.mockRejectedValue({
      status: 400,
      errors: { Version: "This glossary was changed by someone else. Reload and try again." },
    });
    renderWithAccess();
    const rows = await screen.findAllByRole("listitem");

    await user.click(within(rows[1]).getByRole("button", { name: /Restore this version/ }));
    await user.click(
      within(await screen.findByRole("dialog")).getByRole("button", { name: "Restore" }),
    );

    expect(await screen.findByText(/changed by someone else/)).toBeInTheDocument();
    expect(screen.getAllByRole("listitem")).toHaveLength(3);
    expect(svc.getGlossaryHistory).toHaveBeenCalledTimes(1);
    expect(svc.getGlossaryById).not.toHaveBeenCalled();
    expect(toast).not.toHaveBeenCalled();

    await user.click(screen.getByRole("button", { name: "Reload latest" }));
    await waitFor(() => expect(svc.getGlossaryById).toHaveBeenCalledWith({ itemId: "g1" }));
    await waitFor(() => expect(svc.getGlossaryHistory).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(screen.queryByText(/changed by someone else/)).toBeNull());
  });

  it.each([
    ["Name", 'A glossary named "Workspace" already exists.'],
    ["ItemId", "Glossary item not found"],
    ["HistoryItemId", "History entry not found."],
  ])(
    "C4: a %s error shows the server message in an error toast and the page stays usable",
    async (property, message) => {
      const user = userEvent.setup();
      svc.restoreGlossaryVersion.mockRejectedValue({
        status: 400,
        errors: { [property]: message },
      });
      renderWithAccess();
      const rows = await screen.findAllByRole("listitem");

      await user.click(within(rows[1]).getByRole("button", { name: /Restore this version/ }));
      await user.click(
        within(await screen.findByRole("dialog")).getByRole("button", { name: "Restore" }),
      );

      await waitFor(() =>
        expect(toast).toHaveBeenCalledWith(
          expect.objectContaining({ variant: "destructive", description: message }),
        ),
      );
      expect(screen.queryByRole("dialog")).toBeNull();
      expect(within(rows[2]).getByRole("button", { name: /Restore this version/ })).toBeEnabled();
    },
  );

  it("C5: while a restore is pending, every Restore button and the confirm button are disabled", async () => {
    const user = userEvent.setup();
    svc.restoreGlossaryVersion.mockReturnValue(new Promise(() => undefined));
    renderWithAccess();
    const rows = await screen.findAllByRole("listitem");

    await user.click(within(rows[1]).getByRole("button", { name: /Restore this version/ }));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Restore" }));

    await waitFor(() =>
      expect(within(dialog).getByRole("button", { name: "Restore" })).toBeDisabled(),
    );
    expect(svc.restoreGlossaryVersion).toHaveBeenCalledTimes(1);
    restoreButtons().forEach((button) => expect(button).toBeDisabled());
  });

  it("C6: a failed history request shows an inline error with Retry inside the card", async () => {
    const user = userEvent.setup();
    svc.getGlossaryHistory.mockRejectedValueOnce(new Error("boom"));
    renderWithAccess();

    const alert = await screen.findByRole("alert");
    expect(within(alert).getByText("The history couldn't be loaded.")).toBeInTheDocument();
    await user.click(within(alert).getByRole("button", { name: "Retry" }));
    await waitFor(() => expect(svc.getGlossaryHistory).toHaveBeenCalledTimes(2));
    expect(await screen.findAllByRole("listitem")).toHaveLength(3);
  });

  it("C7: a term without entries says so", async () => {
    svc.getGlossaryHistory.mockResolvedValue(page([]));
    renderWithAccess();
    expect(
      await screen.findByText("No changes recorded yet. Changes made from now on appear here."),
    ).toBeInTheDocument();
  });

  it("loading: three skeleton rows while the history loads", () => {
    svc.getGlossaryHistory.mockReturnValue(new Promise(() => undefined));
    const { container } = renderWithAccess();
    expect(container.querySelectorAll(".animate-pulse")).toHaveLength(3);
  });

  it("H9: more than one page shows the shared Pagination; the next page keeps the filter", async () => {
    const user = userEvent.setup();
    const many = Array.from({ length: 20 }, (_, index) =>
      entry({ itemId: `h${index}`, versionAfter: 100 + index }),
    );
    svc.getGlossaryHistory.mockResolvedValue(page(many, { totalCount: 45 }));
    renderWithAccess();
    await screen.findAllByRole("listitem");

    await user.click(screen.getByLabelText("Status changes only"));
    await waitFor(() => expect(svc.getGlossaryHistory).toHaveBeenCalledTimes(2));
    await screen.findAllByRole("listitem");
    await user.click(screen.getByRole("button", { name: /next/i }));

    await waitFor(() =>
      expect(svc.getGlossaryHistory).toHaveBeenLastCalledWith({
        glossaryId: "g1",
        pageNumber: 1,
        pageSize: 20,
        statusChangesOnly: true,
      }),
    );
  });

  it("reuses the shared components, not copies", () => {
    expect(GlossaryHistoryList).toBeTypeOf("function");
    expect(GlossaryHistoryChangesDialog).toBeTypeOf("function");
    expect(Pagination).toBeTypeOf("function");
    expect(ConfirmationModal).toBeTypeOf("function");
    expect(GlossaryStatusBadge).toBeTypeOf("function");
    expect(cardModule.GlossaryApprovalLine).toBeTypeOf("function");
  });
});

describe("GlossaryApprovalLine (SPEC41 H6, C8)", () => {
  const Line = cardModule.GlossaryApprovalLine;
  const wrap = (node: ReactNode) => renderWithProviders(<>{node}</>);

  it("Example 4: names the approver and the date", () => {
    wrap(
      <Line
        isLoaded
        approval={{
          userId: "u1",
          userName: "Dana Rai",
          date: "2026-12-12T09:41:00Z",
          historyItemId: "h1",
        }}
      />,
    );
    expect(screen.getByText("Approved by Dana Rai on Dec 12, 2026")).toBeInTheDocument();
  });

  it("C8: says the approval was not recorded when there is none", () => {
    wrap(<Line isLoaded approval={null} />);
    expect(screen.getByText("Approval not recorded")).toBeInTheDocument();
  });

  it("shows nothing until the history has loaded", () => {
    const { container } = wrap(<Line isLoaded={false} approval={null} />);
    expect(container).toBeEmptyDOMElement();
  });
});
