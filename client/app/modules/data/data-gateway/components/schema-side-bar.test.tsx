import { act, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";

const useSchemaList = vi.fn();

// Capture the notification handler the sidebar registers so tests can invoke it.
// `all` keeps every mounted listener, as the browser would deliver one event to each.
const { notifyRef } = vi.hoisted(() => ({
  notifyRef: { current: null as null | ((data: unknown) => void), all: [] as ((data: unknown) => void)[] },
}));

let pendingSchemaIds: ReadonlySet<string> = new Set();

// The real use-configuration module builds its service's HttpClients at import.
vi.mock("@/modules/data/lib/http", () => mockHttpClientFactory());

vi.mock("@/modules/data/data-gateway/hooks/use-configuration", async (importOriginal) => ({
  // The real list refresh, so the tests see exactly which queries an import notification invalidates.
  refreshSchemaLists: (await importOriginal<typeof import("@/modules/data/data-gateway/hooks/use-configuration")>()).refreshSchemaLists,
  useSchemaList: (...a: unknown[]) => useSchemaList(...a),
  usePendingSchemaIds: () => pendingSchemaIds,
  // For the security page, mounted next to the sidebar in the import-notification tests.
  useSecurityAndPerformanceSchemaList: () => ({ data: undefined, isLoading: true }),
  useCreateSchema: () => ({ mutateAsync: vi.fn() }),
}));

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));

vi.mock("@/modules/data/hooks/use-debounce", () => ({ useDebounce: (v: unknown) => v }));
vi.mock("@/modules/data/hooks/use-notification-listener", () => ({
  useNotificationListener: (_name: string, cb: (data: unknown) => void) => {
    notifyRef.current = cb;
    if (!notifyRef.all.includes(cb)) notifyRef.all.push(cb);
  },
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

import SchemasSidebar from "@/modules/data/data-gateway/components/schema-side-bar";
import SecurityAndPerformance from "@/modules/data/data-gateway/components/security-and-performance/security-and-performance";
import { showErrorToast } from "@/hooks/use-toast";
import { resetHandledImportNotifications } from "@/modules/data/data-gateway/utils/schema-import-notification";

// Cached lists of the current project ("t1") and of another one (§7 examples 1, 2).
const projectListKeys = [
  ["schema-list", "", 1, 10, true, "CreatedDate", "t1", ""],
  ["schema-list", "user", 2, 10, true, "CreatedDate", "t1", "entity"],
  ["unadapted-change-logs", "t1"],
  ["security-performance-schema-list", "t1"],
];
const otherProjectKeys = [
  ["schema-list", "", 1, 10, true, "CreatedDate", "other", ""],
  ["security-performance-schema-list", "other"],
];

/** A query client seeded with both projects' lists, with invalidateQueries spied on. */
function seededQueryClient() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  for (const key of [...projectListKeys, ...otherProjectKeys]) client.setQueryData(key, {});
  const invalidateQueries = vi.spyOn(client, "invalidateQueries");
  const isInvalidated = (key: unknown[]) => client.getQueryState(key)?.isInvalidated;
  const Wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return { Wrapper, invalidateQueries, isInvalidated };
}

function renderSidebar(
  props: Partial<Parameters<typeof SchemasSidebar>[0]> = {},
  Wrapper: (p: { children: ReactNode }) => ReactNode = createWrapper(),
) {
  const onListQueryChange = vi.fn();
  const onAddSchema = vi.fn();
  render(
    <Wrapper>
      <SchemasSidebar
        onAddSchema={onAddSchema}
        filterType="all"
        page={1}
        pageSize={10}
        onListQueryChange={onListQueryChange}
        {...props}
      />
    </Wrapper>,
  );
  return { onListQueryChange, onAddSchema };
}

describe("SchemasSidebar", () => {
  beforeEach(() => {
    pendingSchemaIds = new Set();
    useSchemaList.mockReset();
    notifyRef.all = [];
    vi.mocked(showErrorToast).mockReset();
    resetHandledImportNotifications();
  });

  it("renders the skeleton before data resolves", () => {
    useSchemaList.mockReturnValue({ data: undefined });
    renderSidebar();
    expect(screen.getByText("Schemas")).toBeInTheDocument();
    expect(screen.queryByText("No schemas found")).not.toBeInTheDocument();
    expect(screen.queryByText(/No schemas yet/)).not.toBeInTheDocument();
  });

  // A genuinely empty project (no filter, no search) gets the design's own
  // first-run message, not the generic "no results" one — that one's for
  // when a search or filter comes up empty against schemas that do exist.
  it("renders the design's empty-project message when nothing is filtered or searched", () => {
    useSchemaList.mockReturnValue({ data: { data: { items: [], totalCount: 0 } } });
    renderSidebar();
    expect(screen.getByText(/No schemas yet/)).toBeInTheDocument();
    expect(screen.queryByText("No schemas found")).not.toBeInTheDocument();
  });

  it("renders the generic empty message when a type filter has no matches", () => {
    useSchemaList.mockReturnValue({ data: { data: { items: [], totalCount: 0 } } });
    renderSidebar({ filterType: "1" });
    expect(screen.getByText("No schemas found")).toBeInTheDocument();
    expect(screen.queryByText(/No schemas yet/)).not.toBeInTheDocument();
  });

  it("lists schemas and selects one on click", async () => {
    const user = userEvent.setup();
    useSchemaList.mockReturnValue({
      data: {
        data: {
          items: [
            { id: "a", schemaName: "User", schemaType: 1, totalSchemaReferences: 0 },
            { id: "b", schemaName: "Order", schemaType: 2, totalSchemaReferences: 0 },
          ],
          totalCount: 2,
        },
      },
    });
    const { onListQueryChange } = renderSidebar();

    expect(screen.getByText("User")).toBeInTheDocument();
    expect(screen.getByText("Order")).toBeInTheDocument();

    await user.click(screen.getByText("User"));
    expect(onListQueryChange).toHaveBeenCalledWith({ schemaId: "a" });
  });

  // The Entity/Child filters were a Tabs group, which promises panels that
  // switch. They are pressed-state toggles now, because nothing switches.
  it("changes the filter when a type chip is clicked, and marks the active one", async () => {
    const user = userEvent.setup();
    useSchemaList.mockReturnValue({ data: { data: { items: [], totalCount: 0 } } });
    const { onListQueryChange } = renderSidebar();

    expect(screen.getByRole("button", { name: "All" })).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByRole("button", { name: "Entity" })).toHaveAttribute(
      "aria-pressed",
      "false",
    );

    await user.click(screen.getByRole("button", { name: "Entity" }));
    expect(onListQueryChange).toHaveBeenCalledWith({ type: "1", page: 1 });
  });

  // Publishing moved to the page bar, where the pending count lives. The
  // sidebar button only appeared once a schema existed, so the "unadapted
  // changes" warning could be on screen with nothing to click.
  it("no longer carries a Publish button", () => {
    useSchemaList.mockReturnValue({
      data: {
        data: {
          items: [{ id: "a", schemaName: "User", schemaType: 1, totalSchemaReferences: 0 }],
          totalCount: 1,
        },
      },
    });
    renderSidebar();

    expect(screen.queryByRole("button", { name: /Publish/ })).not.toBeInTheDocument();
  });

  it("paginates to the next page when there are more items than fit a page", async () => {
    const user = userEvent.setup();
    useSchemaList.mockReturnValue({
      data: {
        data: {
          items: [{ id: "a", schemaName: "User", schemaType: 1, totalSchemaReferences: 0 }],
          totalCount: 25,
        },
      },
    });
    const { onListQueryChange } = renderSidebar({ page: 1, pageSize: 10 });

    expect(screen.getByText("1–10 of 25")).toBeInTheDocument();
    // Next is the pager button carrying the chevron-right icon
    const nextBtn = document
      .querySelector("svg.lucide-chevron-right")!
      .closest("button")!;
    await user.click(nextBtn);
    expect(onListQueryChange).toHaveBeenCalledWith({ page: 2 });
  });

  it("paginates to the previous page from a later page", async () => {
    const user = userEvent.setup();
    useSchemaList.mockReturnValue({
      data: {
        data: {
          items: [{ id: "a", schemaName: "User", schemaType: 1, totalSchemaReferences: 0 }],
          totalCount: 25,
        },
      },
    });
    const { onListQueryChange } = renderSidebar({ page: 2, pageSize: 10 });

    const prevBtn = document
      .querySelector("svg.lucide-chevron-left")!
      .closest("button")!;
    await user.click(prevBtn);
    expect(onListQueryChange).toHaveBeenCalledWith({ page: 1 });
  });

  it("syncs the internal selection with the external selected schema id", () => {
    useSchemaList.mockReturnValue({
      data: {
        data: {
          items: [{ id: "a", schemaName: "User", schemaType: 1, totalSchemaReferences: 0 }],
          totalCount: 1,
        },
      },
    });
    renderSidebar({ selectedSchemaId: "a" });
    expect(screen.getByText("User")).toBeInTheDocument();
  });

  it("refreshes the project's schema lists and change logs on a successful import notification (H5)", () => {
    useSchemaList.mockReturnValue({ data: { data: { items: [], totalCount: 0 } } });
    const { Wrapper, invalidateQueries, isInvalidated } = seededQueryClient();
    renderSidebar({}, Wrapper);

    expect(notifyRef.current).toBeTypeOf("function");
    act(() => {
      notifyRef.current!({
        message: {
          denormalizedPayload: JSON.stringify({ Message: { IsSuccess: true } }),
        },
      });
    });

    // The schema lists and security list prove refreshSchemaLists ran (the unscoped call also covers the change logs).
    for (const key of projectListKeys) expect(isInvalidated(key)).toBe(true);
    // The existing unscoped change-log invalidation stays; other projects' lists are left alone.
    expect(invalidateQueries).toHaveBeenCalledWith({ queryKey: ["unadapted-change-logs"] });
    expect(isInvalidated(otherProjectKeys[0])).toBe(false);
    expect(isInvalidated(otherProjectKeys[1])).toBe(false);
    expect(showErrorToast).not.toHaveBeenCalled();
    expect(screen.getByText(/No schemas yet/)).toBeInTheDocument();
  });

  it("ignores an import notification with no payload", () => {
    useSchemaList.mockReturnValue({ data: { data: { items: [], totalCount: 0 } } });
    const { Wrapper, invalidateQueries } = seededQueryClient();
    renderSidebar({}, Wrapper);

    act(() => {
      notifyRef.current!({ message: {} });
    });
    // C5: no list refresh.
    expect(invalidateQueries).not.toHaveBeenCalled();
    expect(screen.getByText(/No schemas yet/)).toBeInTheDocument();
  });

  it("logs an error when the import notification payload is malformed", () => {
    const errorSpy = vi.spyOn(console, "error").mockImplementation(() => {});
    useSchemaList.mockReturnValue({ data: { data: { items: [], totalCount: 0 } } });
    renderSidebar();

    act(() => {
      notifyRef.current!({
        message: { denormalizedPayload: "{not-json" },
      });
    });
    expect(errorSpy).toHaveBeenCalled();
    errorSpy.mockRestore();
  });

  // Rows are native buttons now, so Enter and Space come free rather than from
  // a hand-rolled keydown handler on a div.
  it.each([["{Enter}"], [" "]])("selects a schema when %s is pressed on the row", async (key) => {
    const user = userEvent.setup();
    useSchemaList.mockReturnValue({
      data: {
        data: {
          items: [{ id: "a", schemaName: "User", schemaType: 1, totalSchemaReferences: 0 }],
          totalCount: 1,
        },
      },
    });
    const { onListQueryChange } = renderSidebar();

    screen.getByRole("button", { name: /User/ }).focus();
    await user.keyboard(key);

    expect(onListQueryChange).toHaveBeenCalledWith({ schemaId: "a" });
  });
  // ── Phase 3: flat list ──────────────────────────────────────────────────

  const schemaItem = (over: Record<string, unknown> = {}) => ({
    id: "a",
    schemaName: "User",
    schemaType: 1,
    totalSchemaReferences: 0,
    readAccessLevel: 3,
    writeAccessLevel: 3,
    editAccessLevel: 3,
    deleteAccessLevel: 3,
    ...over,
  });

  // The type used to be hidden unless the All filter was on, which left the
  // Entity/Child filters looking like the only way to tell them apart.
  it("keeps the type tag on the row under every filter", () => {
    useSchemaList.mockReturnValue({
      data: { data: { items: [schemaItem({ schemaType: 2 })], totalCount: 1 } },
    });
    renderSidebar({ filterType: "2" });

    expect(screen.getByRole("button", { name: /User/ })).toHaveTextContent("Child");
  });

  it("dots a schema anyone can read, and says why", () => {
    useSchemaList.mockReturnValue({
      data: { data: { items: [schemaItem({ readAccessLevel: 2 })], totalCount: 1 } },
    });
    renderSidebar();

    expect(screen.getByTitle("Anyone can read this schema")).toBeInTheDocument();
  });

  it("leaves an ordinary schema undotted", () => {
    useSchemaList.mockReturnValue({
      data: { data: { items: [schemaItem({ readAccessLevel: 1 })], totalCount: 1 } },
    });
    renderSidebar();

    expect(screen.queryByTitle(/Anyone can|Any signed-in user/)).not.toBeInTheDocument();
  });

  it("counts what the list is showing", () => {
    useSchemaList.mockReturnValue({
      data: { data: { items: [schemaItem()], totalCount: 42 } },
    });
    renderSidebar();

    expect(screen.getByLabelText("42 schemas")).toBeInTheDocument();
  });

  it("keeps the reference count in reach without a badge", () => {
    useSchemaList.mockReturnValue({
      data: { data: { items: [schemaItem({ totalSchemaReferences: 3 })], totalCount: 1 } },
    });
    renderSidebar();

    expect(screen.getByRole("button", { name: /User/ })).toHaveAttribute(
      "title",
      "User · 3 reference(s)",
    );
  });

  it("marks a schema the live version doesn't contain, in place of its type tag", () => {
    useSchemaList.mockReturnValue({
      data: {
        data: {
          items: [{ id: "a", schemaName: "InventoryItem", schemaType: 1, isLive: false }],
          totalCount: 1,
        },
      },
    });
    renderSidebar();
    const row = screen.getByRole("button", { name: /InventoryItem/ });
    expect(row).toHaveTextContent("Not live");
    expect(row).not.toHaveTextContent("Entity");
    expect(row).toHaveAttribute("title", "InventoryItem · Not live");
  });

  it("marks a live schema with unpublished changes and keeps its type tag", () => {
    pendingSchemaIds = new Set(["a"]);
    useSchemaList.mockReturnValue({
      data: {
        data: {
          items: [
            { id: "a", schemaName: "Customer", schemaType: 1, isLive: true },
            { id: "b", schemaName: "Order", schemaType: 1, isLive: true },
          ],
          totalCount: 2,
        },
      },
    });
    renderSidebar();
    const changed = screen.getByRole("button", { name: /Customer/ });
    expect(changed).toHaveTextContent("Entity");
    expect(changed).toHaveAttribute("title", "Customer · Unpublished changes");
    expect(screen.getByLabelText("Unpublished changes")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Order/ })).toHaveAttribute("title", "Order");
  });

  it("shows only Not live when a schema that isn't live also has pending changes", () => {
    pendingSchemaIds = new Set(["a"]);
    useSchemaList.mockReturnValue({
      data: { data: { items: [{ id: "a", schemaName: "InventoryItem", schemaType: 1, isLive: false }], totalCount: 1 } },
    });
    renderSidebar();
    expect(screen.getByText("Not live")).toBeInTheDocument();
    expect(screen.queryByLabelText("Unpublished changes")).not.toBeInTheDocument();
  });

  it("marks nothing while the live version is unknown", () => {
    pendingSchemaIds = new Set(["a"]);
    useSchemaList.mockReturnValue({
      data: { data: { items: [{ id: "a", schemaName: "Customer", schemaType: 1 }], totalCount: 1 } },
    });
    renderSidebar();
    expect(screen.queryByText("Not live")).not.toBeInTheDocument();
    expect(screen.queryByLabelText("Unpublished changes")).not.toBeInTheDocument();
  });
  describe("failed import notifications", () => {
    const failed = (payload: Record<string, unknown>) => ({
      message: { denormalizedPayload: JSON.stringify({ IsSuccess: false, FileId: "f1", ...payload }) },
    });
    const deliver = (data: unknown) =>
      act(() => {
        // Every mounted listener receives the event, as with a window CustomEvent.
        notifyRef.all.forEach((listener) => listener(data));
      });

    function renderBothListeners(Wrapper: (p: { children: ReactNode }) => ReactNode = createWrapper()) {
      useSchemaList.mockReturnValue({ data: { data: { items: [], totalCount: 0 } } });
      render(
        <Wrapper>
          <SchemasSidebar onAddSchema={vi.fn()} filterType="all" page={1} pageSize={10} onListQueryChange={vi.fn()} />
          <SecurityAndPerformance onSchemaRowClick={vi.fn()} onNavigateToSchemas={vi.fn()} onSchemaCreated={vi.fn()} />
        </Wrapper>,
      );
      expect(notifyRef.all).toHaveLength(2);
    }

    it("shows one toast listing the validation messages when both listeners are mounted", () => {
      // H8 / C9
      renderBothListeners();
      deliver(failed({ CorrelationId: "c-1", Errors: ["Document[0]: CollectionName 'sb_Orders' is already used by schema 'Order'."] }));

      expect(showErrorToast).toHaveBeenCalledTimes(1);
      expect(showErrorToast).toHaveBeenCalledWith({
        title: "Schema import failed:",
        errors: ["Document[0]: CollectionName 'sb_Orders' is already used by schema 'Order'."],
      });
    });

    it("does not show the same notification twice, and shows the generic text without messages", () => {
      // C9 / C8
      renderBothListeners();
      deliver(failed({ CorrelationId: "c-2", Errors: ["x"] }));
      deliver(failed({ CorrelationId: "c-2", Errors: ["x"] }));
      deliver(failed({ CorrelationId: "c-3", Errors: [] }));

      expect(showErrorToast).toHaveBeenCalledTimes(2);
      expect(showErrorToast).toHaveBeenLastCalledWith({ errors: "Error processing import schema" });
    });

    it("refreshes no list for a failed import, even with both listeners mounted (C4)", () => {
      const { Wrapper, invalidateQueries } = seededQueryClient();
      renderBothListeners(Wrapper);
      deliver(failed({ CorrelationId: "c-5", Errors: ["x"] }));

      expect(showErrorToast).toHaveBeenCalledTimes(1);
      expect(invalidateQueries).not.toHaveBeenCalled();
    });

    it("shows no error toast for a successful import, and each listener refreshes the project's lists once (C6, P2)", () => {
      const { Wrapper, invalidateQueries, isInvalidated } = seededQueryClient();
      renderBothListeners(Wrapper);
      deliver({ message: { denormalizedPayload: JSON.stringify({ IsSuccess: true, Errors: [], CorrelationId: "c-4" }) } });

      expect(showErrorToast).not.toHaveBeenCalled();
      for (const key of projectListKeys) expect(isInvalidated(key)).toBe(true);
      expect(isInvalidated(otherProjectKeys[0])).toBe(false);
      // One unscoped change-log invalidation and one schema-list refresh per listener.
      const calls = invalidateQueries.mock.calls.map(([filters]) => filters);
      expect(calls.filter((f) => typeof f?.predicate === "function")).toHaveLength(2);
      expect(calls.filter((f) => f?.queryKey?.length === 1 && f.queryKey[0] === "unadapted-change-logs")).toHaveLength(2);
    });
  });
});
