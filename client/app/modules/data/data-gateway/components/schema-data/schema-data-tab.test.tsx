import { StrictMode, type ComponentProps } from "react";
import { act, cleanup, render, screen, waitFor, within } from "@testing-library/react";
import { buildClientSchema, buildSchema, introspectionFromSchema, parse, validate } from "graphql";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";

const executeGraphQL = vi.fn();
const exportSchemaData = vi.fn();
const projection = vi.hoisted(() => ({ fields: ["name"] }));

vi.mock("@/modules/data/data-gateway/hooks/use-configuration", () => ({
  useExecuteGraphQL: () => ({ mutateAsync: executeGraphQL }),
  useSchemaDataExport: () => ({ mutateAsync: exportSchemaData, isPending: false }),
}));

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantSlug: "slug1" } }),
  // http-client.ts constructs HttpClient instances at import time and re-exports HttpError.
  HttpClient: class {
    get() {}
    post() {}
    put() {}
    delete() {}
  },
  // The tab narrows on `err instanceof HttpError` to tell a 404 apart from any
  // other failure. Leaving it off the mock made that check throw inside the
  // catch block, so no error ever reached the screen.
  // Shaped like genesis-os: the message is the JSON text of `errors`, and the
  // gateway's errors array stays available on `errors`.
  HttpError: class HttpError extends Error {
    errors: unknown;
    constructor(
      public status: number,
      body?: { errors?: unknown },
    ) {
      super(JSON.stringify(body?.errors));
      this.errors = body?.errors;
    }
  },
}));

vi.mock("@/modules/data/data-gateway/components/schema-data/toolbar/filter-popover", () => ({
  FilterPopover: ({ onApply }: { onApply: (f: string) => void }) => (
    <button onClick={() => onApply('{"name":"x"}')}>apply-filter</button>
  ),
}));
vi.mock("@/modules/data/data-gateway/components/schema-data/toolbar/projection-popover", () => ({
  ProjectionPopover: ({ onApply }: { onApply: (f: string[]) => void }) => (
    <button onClick={() => onApply(projection.fields)}>apply-projection</button>
  ),
}));
vi.mock("@/modules/data/data-gateway/components/schema-data/toolbar/sort-popover", () => ({
  SortPopover: ({
    onApply,
    onClear,
  }: {
    onApply: (f: string, d: "asc" | "desc") => void;
    onClear: () => void;
  }) => (
    <>
      <button onClick={() => onApply("name", "desc")}>apply-sort</button>
      <button onClick={onClear}>clear-sort</button>
    </>
  ),
}));
vi.mock("@/modules/data/data-gateway/components/schema-data/toolbar/reset-button", () => ({
  ResetButton: ({ onReset }: { onReset: () => void }) => (
    <button onClick={onReset}>reset-all</button>
  ),
}));
vi.mock("@/modules/data/data-gateway/components/schema-data/toolbar/data-pagination", () => ({
  DataPagination: ({
    onPageChange,
    onPageSizeChange,
  }: {
    onPageChange: (p: number) => void;
    onPageSizeChange: (v: string) => void;
  }) => (
    <>
      <button onClick={() => onPageChange(2)}>next-page</button>
      <button onClick={() => onPageSizeChange("50")}>size-50</button>
    </>
  ),
}));

import { INTROSPECTION_WAIT_MS, SchemaDataTab } from "@/modules/data/data-gateway/components/schema-data/schema-data-tab";
import { HttpError } from "@/modules/data/lib/http";

const fields = [
  { name: "name", isArray: false },
  { name: "email", isArray: false, isPIIData: true },
];

function renderTab(previewData: Record<string, unknown> = {}) {
  render(
    <TooltipProvider>
      <SchemaDataTab schemaName="User" fields={fields} previewData={previewData} />
    </TooltipProvider>,
  );
}

describe("SchemaDataTab", () => {
  beforeEach(() => {
    executeGraphQL.mockReset();
    projection.fields = ["name"];
  });

  it("fetches on mount with a query for the schema and renders rows", async () => {
    executeGraphQL.mockResolvedValue({
      data: { getUsers: { items: [{ name: "Alice", email: "a@b.c" }], totalCount: 1 } },
    });
    renderTab();

    expect(await screen.findByText("Alice")).toBeInTheDocument();
    expect(executeGraphQL).toHaveBeenCalledWith(
      expect.objectContaining({
        projectShortKey: "slug1",
        query: expect.stringContaining("getUsers("),
      }),
    );
  });

  it("shows the empty state when no records come back", async () => {
    executeGraphQL.mockResolvedValue({
      data: { getUsers: { items: [], totalCount: 0 } },
    });
    renderTab();
    expect(await screen.findByText("No data found")).toBeInTheDocument();
  });

  it("shows the error state when the query fails", async () => {
    executeGraphQL.mockRejectedValue(new Error("boom"));
    renderTab();

    expect(await screen.findByText("Failed to fetch data")).toBeInTheDocument();
    expect(screen.getByText("boom")).toBeInTheDocument();
  });

  it("switches to the JSON view when its toggle is clicked", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue({
      data: { getUsers: { items: [{ name: "Alice", email: "a@b.c" }], totalCount: 1 } },
    });
    renderTab();
    await screen.findByText("Alice");

    await user.click(screen.getByRole("button", { name: "JSON view" }));
    // JSON view labels each record with a #index
    expect(await screen.findByText("#1")).toBeInTheDocument();
  });

  it("masks PII columns in the fetched data", async () => {
    executeGraphQL.mockResolvedValue({
      data: {
        getUsers: {
          items: [{ name: "Alice", email: "secret@example.com" }],
          totalCount: 1,
        },
      },
    });
    renderTab();
    await screen.findByText("Alice");

    await waitFor(() =>
      expect(screen.queryByText("secret@example.com")).not.toBeInTheDocument(),
    );
    expect(screen.getByText("••••••••")).toBeInTheDocument();
  });

  it("builds a nested selection set from preview data on mount", async () => {
    executeGraphQL.mockResolvedValue({
      data: { getUsers: { items: [], totalCount: 0 } },
    });
    render(
      <TooltipProvider>
        <SchemaDataTab
          schemaName="User"
          fields={[
            { name: "name", isArray: false },
            { name: "tags", isArray: true },
            { name: "address", isArray: false },
          ]}
          previewData={{
            name: "n",
            tags: [{ label: "l", meta: { a: 1 } }],
            address: { city: "c" },
          }}
        />
      </TooltipProvider>,
    );
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalled());
    const query = executeGraphQL.mock.calls[0][0].query as string;
    expect(query).toContain("tags {");
    expect(query).toContain("address {");
  });

  it("applies a filter and re-queries with a filter clause", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue({ data: { getUsers: { items: [], totalCount: 0 } } });
    renderTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalled());

    await user.click(screen.getByText("apply-filter"));
    await waitFor(() => {
      const last = executeGraphQL.mock.calls.at(-1)![0].query as string;
      expect(last).toContain(String.raw`filter: "{\"name\":\"x\"}"`);
    });
  });

  it("applies a projection and re-queries", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue({ data: { getUsers: { items: [], totalCount: 0 } } });
    renderTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalled());
    const before = executeGraphQL.mock.calls.length;
    await user.click(screen.getByText("apply-projection"));
    await waitFor(() =>
      expect(executeGraphQL.mock.calls.length).toBeGreaterThan(before),
    );
  });

  it("applies a sort and re-queries with a sort clause", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue({ data: { getUsers: { items: [], totalCount: 0 } } });
    renderTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalled());

    await user.click(screen.getByText("apply-sort"));
    await waitFor(() => {
      const last = executeGraphQL.mock.calls.at(-1)![0].query as string;
      expect(last).toContain(String.raw`sort: "{\"name\":-1}"`);
    });
  });

  it("changes page and page size through pagination", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue({ data: { getUsers: { items: [{ name: "A" }], totalCount: 40 } } });
    renderTab();
    await screen.findByText("A");
    const before = executeGraphQL.mock.calls.length;

    await user.click(screen.getByText("next-page"));
    await user.click(screen.getByText("size-50"));
    await waitFor(() =>
      expect(executeGraphQL.mock.calls.length).toBeGreaterThan(before + 1),
    );
  });

  it("resets all filters through the reset button", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue({ data: { getUsers: { items: [], totalCount: 0 } } });
    renderTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalled());
    const before = executeGraphQL.mock.calls.length;
    await user.click(screen.getByText("reset-all"));
    await waitFor(() =>
      expect(executeGraphQL.mock.calls.length).toBeGreaterThan(before),
    );
  });

  it("refreshes the current page via the refresh button", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue({ data: { getUsers: { items: [], totalCount: 0 } } });
    renderTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalled());
    const before = executeGraphQL.mock.calls.length;
    await user.click(screen.getByRole("button", { name: "Refresh data" }));
    await waitFor(() =>
      expect(executeGraphQL.mock.calls.length).toBeGreaterThan(before),
    );
  });

  it("shows a server-status message on a 404 error", async () => {
    executeGraphQL.mockRejectedValue(new HttpError(404, { errors: {} }));
    renderTab();
    expect(
      await screen.findByText("Please check the server status"),
    ).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------
// Drift between the form fields and the published gateway type
// ---------------------------------------------------------------------------

type Ref = { kind: string; name: string | null; ofType: Ref | null };
const scalarRef: Ref = { kind: "SCALAR", name: "String", ofType: null };
const objectRef = (name: string): Ref => ({ kind: "OBJECT", name, ofType: null });
const listRef = (ofType: Ref): Ref => ({ kind: "LIST", name: null, ofType });
const gqlField = (name: string, type: Ref = scalarRef) => ({ name, args: [], type });

/** `Query.getUsers → UserResult.items: [User]` with the given User fields. */
function userIntrospection(userFields: string[], extraQueryFields: string[] = []) {
  return {
    data: {
      __schema: {
        queryType: { name: "Query" },
        types: [
          {
            kind: "OBJECT",
            name: "Query",
            fields: [
              gqlField("getUsers", objectRef("UserResult")),
              ...extraQueryFields.map((name) => gqlField(name, objectRef("UserResult"))),
            ],
          },
          {
            kind: "OBJECT",
            name: "UserResult",
            fields: [gqlField("totalCount"), gqlField("items", listRef(objectRef("User")))],
          },
          { kind: "OBJECT", name: "User", fields: userFields.map((name) => gqlField(name)) },
        ],
      },
    },
  };
}

const driftFields = [
  { name: "name", isArray: false },
  { name: "email", isArray: false, isPIIData: true },
  { name: "age", isArray: false },
];

type TabProps = ComponentProps<typeof SchemaDataTab>;

function renderDataTab(overrides: Partial<TabProps> = {}) {
  const props: TabProps = {
    schemaName: "User",
    fields: driftFields,
    previewData: {},
    rawIntrospection: userIntrospection(["name", "email"]),
    ...overrides,
  };
  const view = render(
    <TooltipProvider>
      <SchemaDataTab {...props} />
    </TooltipProvider>,
  );
  const rerender = (next: Partial<TabProps>) =>
    view.rerender(
      <TooltipProvider>
        <SchemaDataTab {...props} {...next} />
      </TooltipProvider>,
    );
  return { ...view, rerender };
}

/** The top-level names inside `items { … }` of a sent query. */
function selectedNames(query: string): string[] {
  const items = query.split("items {\n")[1].split("\n    }\n")[0];
  return items
    .split("\n")
    .filter((line) => /^ {6}\S/.test(line))
    .map((line) => line.trim().replace(/ \{$/, ""));
}

const lastQuery = () => executeGraphQL.mock.calls.at(-1)![0].query as string;
const rowsResponse = (items: Record<string, unknown>[], totalCount = items.length) => ({
  data: { getUsers: { items, totalCount } },
});
const fieldError = (message: string) => new HttpError(400, { errors: [{ message }] });

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

const hasSkeleton = (container: HTMLElement) => container.querySelector(".animate-pulse") !== null;

describe("SchemaDataTab drift handling", () => {
  beforeEach(() => {
    executeGraphQL.mockReset();
    projection.fields = ["name"];
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  it("H1: selects the same fields in the same order as the form-built query when nothing drifted", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    const fields = driftFields.slice(0, 2);
    const formBuilt = renderDataTab({ fields, rawIntrospection: undefined });
    await screen.findByText("Alice");
    const formQuery = lastQuery();
    formBuilt.unmount();

    renderDataTab({ fields });
    await screen.findByText("Alice");
    expect(executeGraphQL).toHaveBeenCalledTimes(2);
    expect(lastQuery()).toBe(formQuery);
    expect(selectedNames(lastQuery())).toEqual(["name", "email"]);
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
  });

  it("H2/H3/H7: leaves out the missing field, renders rows in every view and lists it in the notice", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice", email: "a@b.c" }]));
    renderDataTab();

    expect(await screen.findByText("Alice")).toBeInTheDocument();
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    expect(selectedNames(lastQuery())).toEqual(["name", "email"]);
    const notice = screen.getByRole("status");
    expect(notice).toHaveTextContent("Some fields aren't in the live version yet");
    expect(notice).toHaveTextContent("They're left out of the results until you publish the schema:");
    expect(within(notice).getAllByRole("listitem").map((li) => li.textContent)).toEqual(["age"]);
    expect(screen.queryByText("Failed to fetch data")).not.toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "JSON view" }));
    expect(await screen.findByText("#1")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "List view" }));
    expect(await screen.findByText("Alice")).toBeInTheDocument();
    expect(screen.getByRole("status")).toBeInTheDocument();
  });

  it("H3: lists each missing field once, in form order", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([]));
    renderDataTab({
      fields: [
        { name: "zeta", isArray: false },
        { name: "name", isArray: false },
        { name: "alpha", isArray: false },
        { name: "zeta", isArray: false },
      ],
    });
    const notice = await screen.findByRole("status");
    expect(within(notice).getAllByRole("listitem").map((li) => li.textContent)).toEqual(["zeta", "alpha"]);
  });

  it("H6: shows the notice together with the empty state", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([]));
    renderDataTab();
    expect(await screen.findByText("No data found")).toBeInTheDocument();
    expect(screen.getByText("This schema has no records yet.")).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("age");
  });

  it("H13/C16: uses the shared Alert's warning variant with wrapping monospace names", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([]));
    renderDataTab();
    const notice = await screen.findByRole("status");
    expect(notice).toHaveAttribute("data-slot", "alert");
    expect(notice).toHaveClass("border-warning-500/50", "bg-warning-100", "text-warning-800", "shrink-0");
    expect(notice.querySelector("svg")).toHaveAttribute("aria-hidden", "true");
    expect(notice.querySelector("[data-slot=alert-title]")).toHaveClass("line-clamp-none");
    expect(within(notice).getByText("age")).toHaveClass("break-all", "font-mono");
  });

  it("H4: builds nested selections from the introspected object type", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([]));
    const raw = userIntrospection(["name"]);
    const userType = raw.data.__schema.types[2];
    userType.fields.push(gqlField("address", objectRef("Address")));
    raw.data.__schema.types.push({ kind: "OBJECT", name: "Address", fields: [gqlField("city")] });
    renderDataTab({
      fields: [
        { name: "name", isArray: false },
        { name: "address", isArray: false },
      ],
      // The saved child definition, which the live type no longer matches.
      previewData: { address: { street: "s", city: "c" } },
      rawIntrospection: raw,
    });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    expect(lastQuery()).toContain("      address {\n        city\n      }");
    expect(lastQuery()).not.toContain("street");
  });

  it("H5/E5/C1: waits on the skeleton while introspection is pending, then sends exactly one query", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    const { container, rerender } = renderDataTab({
      rawIntrospection: undefined,
      introspectionPending: true,
    });

    expect(hasSkeleton(container)).toBe(true);
    await act(async () => {});
    expect(executeGraphQL).not.toHaveBeenCalled();
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
    expect(screen.queryByText("Failed to fetch data")).not.toBeInTheDocument();

    rerender({ rawIntrospection: userIntrospection(["name", "email"]), introspectionPending: false });
    expect(await screen.findByText("Alice")).toBeInTheDocument();
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    expect(selectedNames(lastQuery())).toEqual(["name", "email"]);
    expect(screen.getByRole("status")).toHaveTextContent("age");
  });

  it("C11: sends nothing when the tab unmounts while introspection is pending", () => {
    vi.useFakeTimers();
    const { unmount } = renderDataTab({ rawIntrospection: undefined, introspectionPending: true });
    unmount();
    act(() => {
      vi.advanceTimersByTime(30_000);
    });
    expect(executeGraphQL).not.toHaveBeenCalled();
  });

  it("C19: stops waiting after 15 s and queries from the form fields, then skips an unchanged selection", async () => {
    vi.useFakeTimers();
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    const fields = driftFields.slice(0, 2);
    const { rerender } = renderDataTab({
      fields,
      rawIntrospection: undefined,
      introspectionPending: true,
    });

    await act(async () => {
      vi.advanceTimersByTime(14_900);
    });
    expect(executeGraphQL).not.toHaveBeenCalled();

    await act(async () => {
      vi.advanceTimersByTime(100);
    });
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    expect(selectedNames(lastQuery())).toEqual(["name", "email"]);
    expect(screen.getByText("Alice")).toBeInTheDocument();

    rerender({ fields, rawIntrospection: userIntrospection(["name", "email"]), introspectionPending: false });
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
  });

  it("C19: re-queries once if introspection resolves after the wait with a different selection", async () => {
    vi.useFakeTimers();
    executeGraphQL.mockResolvedValue(rowsResponse([]));
    const { rerender } = renderDataTab({ rawIntrospection: undefined, introspectionPending: true });
    await act(async () => {
      vi.advanceTimersByTime(15_000);
    });
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    expect(selectedNames(lastQuery())).toEqual(["name", "email", "age"]);

    rerender({ rawIntrospection: userIntrospection(["name", "email"]), introspectionPending: false });
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(2);
    expect(selectedNames(lastQuery())).toEqual(["name", "email"]);
  });

  it("keeps a filter applied while waiting and sends it with the first query", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([]));
    const { rerender } = renderDataTab({ rawIntrospection: undefined, introspectionPending: true });

    await user.click(screen.getByText("apply-filter"));
    expect(executeGraphQL).not.toHaveBeenCalled();

    rerender({ rawIntrospection: userIntrospection(["name", "email"]), introspectionPending: false });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    expect(lastQuery()).toContain("filter:");
  });

  it("H8: keeps the drift-filtered selection for paging, filter, sort, reset and refresh", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "A" }], 40));
    renderDataTab();
    await screen.findByText("A");

    for (const label of ["next-page", "size-50", "apply-filter", "apply-sort", "reset-all"]) {
      const before = executeGraphQL.mock.calls.length;
      await user.click(screen.getByText(label));
      await waitFor(() => expect(executeGraphQL.mock.calls.length).toBe(before + 1));
      expect(selectedNames(lastQuery())).toEqual(["name", "email"]);
      await screen.findByText("A");
    }
    const before = executeGraphQL.mock.calls.length;
    await user.click(screen.getByRole("button", { name: "Refresh data" }));
    await waitFor(() => expect(executeGraphQL.mock.calls.length).toBe(before + 1));
    expect(selectedNames(lastQuery())).toEqual(["name", "email"]);
  });

  it("H9: ignores a missing field in the projection", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([]));
    renderDataTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));

    projection.fields = ["age", "name"];
    await user.click(screen.getByText("apply-projection"));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    expect(selectedNames(lastQuery())).toEqual(["name"]);
  });

  it("H9: selects every selectable field when the projection keeps none", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([]));
    renderDataTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));

    projection.fields = ["age"];
    await user.click(screen.getByText("apply-projection"));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    expect(selectedNames(lastQuery())).toEqual(["name", "email"]);
  });

  it("H10: re-queries once with the current page, filter and sort when introspection changes the selection", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "A" }], 40));
    const { rerender } = renderDataTab();
    await screen.findByText("A");
    await user.click(screen.getByText("apply-filter"));
    await screen.findByText("A");
    await user.click(screen.getByText("apply-sort"));
    await screen.findByText("A");
    await user.click(screen.getByText("next-page"));
    await screen.findByText("A");
    const before = executeGraphQL.mock.calls.length;
    expect(screen.getByRole("status")).toHaveTextContent("age");

    // A publish re-seeds introspection, now with "age".
    rerender({ rawIntrospection: userIntrospection(["name", "email", "age"]) });
    await waitFor(() => expect(executeGraphQL.mock.calls.length).toBe(before + 1));
    const query = lastQuery();
    expect(selectedNames(query)).toEqual(["name", "email", "age"]);
    expect(query).toContain("pageNo: 2");
    expect(query).toContain("filter:");
    expect(query).toContain("sort:");
    await screen.findByText("A");
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
    await act(async () => {});
    expect(executeGraphQL.mock.calls.length).toBe(before + 1);
  });

  it("C10/E10: sends nothing when the parent re-renders with equal but new props", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    const raw = userIntrospection(["name", "email"]);
    const { rerender } = renderDataTab({ rawIntrospection: raw });
    await screen.findByText("Alice");

    rerender({
      fields: structuredClone(driftFields),
      previewData: {},
      rawIntrospection: structuredClone(raw),
    });
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
  });

  it("C9: ignores an older request that settles after a newer one", async () => {
    const user = userEvent.setup();
    const first = deferred<unknown>();
    const second = deferred<unknown>();
    executeGraphQL.mockReturnValueOnce(first.promise).mockReturnValueOnce(second.promise);
    renderDataTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));

    await user.click(screen.getByText("apply-filter"));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));

    await act(async () => second.resolve(rowsResponse([{ name: "Newer" }])));
    expect(await screen.findByText("Newer")).toBeInTheDocument();

    await act(async () => first.resolve(rowsResponse([{ name: "Older" }])));
    expect(screen.queryByText("Older")).not.toBeInTheDocument();
    expect(screen.getByText("Newer")).toBeInTheDocument();
  });

  it("C9: ignores an older request's error and loading state", async () => {
    const user = userEvent.setup();
    const first = deferred<unknown>();
    const second = deferred<unknown>();
    executeGraphQL.mockReturnValueOnce(first.promise).mockReturnValueOnce(second.promise);
    const { container } = renderDataTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    await user.click(screen.getByText("apply-filter"));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));

    await act(async () => first.reject(new Error("stale failure")));
    expect(screen.queryByText("stale failure")).not.toBeInTheDocument();
    expect(hasSkeleton(container)).toBe(true);

    await act(async () => second.resolve(rowsResponse([{ name: "Newer" }])));
    expect(await screen.findByText("Newer")).toBeInTheDocument();
  });

  it("H11/E7/C17: maps field errors to an actionable message with keyboard-operable details", async () => {
    const user = userEvent.setup();
    const error = fieldError("Field `Start` does not exist on type `AttendanceBreak`.");
    executeGraphQL.mockRejectedValue(error);
    renderDataTab({ rawIntrospection: undefined });

    expect(await screen.findByText("Failed to fetch data")).toBeInTheDocument();
    expect(screen.getByText("The live version doesn't have these fields yet:")).toBeInTheDocument();
    expect(screen.getByText("Start (on AttendanceBreak)")).toBeInTheDocument();
    expect(screen.getByText("Publish the schema, then refresh.")).toBeInTheDocument();
    expect(screen.queryByRole("status")).not.toBeInTheDocument();

    const toggle = screen.getByRole("button", { name: "Show details" });
    expect(toggle).toHaveAttribute("aria-expanded", "false");
    const details = document.getElementById(toggle.getAttribute("aria-controls")!)!;
    expect(details).not.toBeVisible();
    expect(details.textContent).toBe(error.message);

    toggle.focus();
    await user.keyboard("{Enter}");
    expect(toggle).toHaveAttribute("aria-expanded", "true");
    expect(toggle).toHaveTextContent("Hide details");
    expect(details).toBeVisible();
    expect(details).toHaveTextContent("does not exist on type");

    await user.keyboard(" ");
    expect(toggle).toHaveAttribute("aria-expanded", "false");
    expect(details).not.toBeVisible();
  });

  it("H11: names each field and type once", async () => {
    executeGraphQL.mockRejectedValue(
      new HttpError(400, {
        errors: [
          { message: "Field `StartTimeUtc` does not exist on type `Attendance`." },
          { message: "Field `Start` does not exist on type `AttendanceBreak`." },
          { message: "Field `Start` does not exist on type `AttendanceBreak`." },
        ],
      }),
    );
    renderDataTab({ rawIntrospection: undefined });
    await screen.findByText("Failed to fetch data");
    expect(screen.getAllByRole("listitem").map((li) => li.textContent)).toEqual([
      "StartTimeUtc (on Attendance)",
      "Start (on AttendanceBreak)",
    ]);
  });

  it("H12/E6: still queries a schema missing from the live version and explains the error", async () => {
    executeGraphQL.mockRejectedValue(fieldError("Field `getDraftThings` does not exist on type `Query`."));
    renderDataTab({ schemaName: "DraftThing", fields: [{ name: "title", isArray: false }] });

    expect(await screen.findByText("Failed to fetch data")).toBeInTheDocument();
    expect(
      screen.getByText("This schema isn't in the live version yet. Publish it, then refresh."),
    ).toBeInTheDocument();
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    expect(lastQuery()).toContain("getDraftThings(");
    expect(selectedNames(lastQuery())).toEqual(["title"]);
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Show details" })).toBeInTheDocument();
  });

  it("H12: recognises the missing list field on the default query type without introspection", async () => {
    executeGraphQL.mockRejectedValue(fieldError("Field `getUsers` does not exist on type `Query`."));
    renderDataTab({ rawIntrospection: undefined });
    expect(
      await screen.findByText("This schema isn't in the live version yet. Publish it, then refresh."),
    ).toBeInTheDocument();
  });

  it("C8/E11: keeps today's message for a mixed error list", async () => {
    const error = new HttpError(400, {
      errors: [{ message: "Field `X` does not exist on type `A`." }, { message: "Unexpected Execution Error" }],
    });
    executeGraphQL.mockRejectedValue(error);
    renderDataTab({ rawIntrospection: undefined });
    expect(await screen.findByText("Failed to fetch data")).toBeInTheDocument();
    expect(screen.getByText(error.message)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Show details" })).not.toBeInTheDocument();
  });

  it("C8: keeps today's message for a non-HttpError value", async () => {
    executeGraphQL.mockRejectedValue("plain failure");
    renderDataTab();
    expect(await screen.findByText("plain failure")).toBeInTheDocument();
  });

  it("C7: keeps the server-status message on a 404 with drift", async () => {
    executeGraphQL.mockRejectedValue(new HttpError(404, { errors: {} }));
    renderDataTab();
    expect(await screen.findByText("Please check the server status")).toBeInTheDocument();
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
  });

  it("C12: masks a PII field that the live type serves", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice", email: "secret@example.com" }]));
    renderDataTab();
    await screen.findByText("Alice");
    expect(screen.queryByText("secret@example.com")).not.toBeInTheDocument();
    expect(screen.getByText("••••••••")).toBeInTheDocument();
  });

  it("C18: renders HTML-like error text literally", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockRejectedValue(fieldError("Field `<b>x</b>` does not exist on type `A`."));
    const { container } = renderDataTab({ rawIntrospection: undefined });
    expect(await screen.findByText("<b>x</b> (on A)")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Show details" }));
    expect(container.querySelector("b")).toBeNull();
  });

  it("C2/C3: builds the form query without a notice when introspection is malformed or throws", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    const consoleError = vi.spyOn(console, "error").mockImplementation(() => {});
    const throwing = {
      get data(): unknown {
        throw new Error("broken introspection");
      },
    };
    const { unmount } = renderDataTab({ rawIntrospection: throwing });
    await screen.findByText("Alice");
    expect(selectedNames(lastQuery())).toEqual(["name", "email", "age"]);
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
    expect(consoleError).toHaveBeenCalled();
    consoleError.mockRestore();
    unmount();

    renderDataTab({ rawIntrospection: { data: { __schema: { types: {} } } } });
    await screen.findByText("Alice");
    expect(selectedNames(lastQuery())).toEqual(["name", "email", "age"]);
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
  });

  it("starts over with a fresh first query when the schema changes", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }], 40));
    const user = userEvent.setup();
    const { rerender } = renderDataTab();
    await screen.findByText("Alice");
    await user.click(screen.getByText("next-page"));
    await screen.findByText("Alice");

    executeGraphQL.mockResolvedValue({ data: { getAccounts: { items: [], totalCount: 0 } } });
    rerender({ schemaName: "Account", fields: [{ name: "title", isArray: false }] });
    await waitFor(() => expect(lastQuery()).toContain("getAccounts("));
    expect(lastQuery()).toContain("pageNo: 1");
    expect(await screen.findByText("No data found")).toBeInTheDocument();
  });

  it("H12: re-queries once when a publish brings the schema into the live version", async () => {
    executeGraphQL.mockRejectedValueOnce(fieldError("Field `getUsers` does not exist on type `Query`."));
    const notLive = userIntrospection(["name"]);
    notLive.data.__schema.types[0].fields = [];
    const fields = [{ name: "name", isArray: false }];
    const { rerender } = renderDataTab({ fields, rawIntrospection: notLive });
    await screen.findByText("This schema isn't in the live version yet. Publish it, then refresh.");

    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    // Same selection text as before, but the schema is now served.
    rerender({ fields, rawIntrospection: userIntrospection(["name"]) });
    expect(await screen.findByText("Alice")).toBeInTheDocument();
    expect(executeGraphQL).toHaveBeenCalledTimes(2);
  });

  it("does not re-query on its own when only the form-built selection changes", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    const fields = [{ name: "address", isArray: false }];
    const { rerender } = renderDataTab({ fields, rawIntrospection: undefined, previewData: {} });
    await screen.findByText("Alice");

    rerender({ fields, rawIntrospection: undefined, previewData: { address: { city: "c" } } });
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
  });

  it("still sends user actions when introspection is pending again after the first query", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    const { rerender } = renderDataTab();
    await screen.findByText("Alice");

    rerender({ introspectionPending: true });
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    await user.click(screen.getByText("apply-filter"));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    expect(lastQuery()).toContain("filter:");
    expect(await screen.findByText("Alice")).toBeInTheDocument();
  });

  it("ignores the previous schema's response after a schema change", async () => {
    const first = deferred<unknown>();
    executeGraphQL.mockReturnValueOnce(first.promise);
    const { rerender, container } = renderDataTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));

    rerender({ schemaName: "Account", rawIntrospection: undefined, introspectionPending: true });
    await act(async () => first.resolve(rowsResponse([{ name: "OldRow" }])));
    expect(screen.queryByText("OldRow")).not.toBeInTheDocument();
    expect(hasSkeleton(container)).toBe(true);
  });

  it("renders rows under StrictMode's double effects", async () => {
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    render(
      <StrictMode>
        <TooltipProvider>
          <SchemaDataTab
            schemaName="User"
            fields={driftFields}
            previewData={{}}
            rawIntrospection={userIntrospection(["name", "email"])}
          />
        </TooltipProvider>
      </StrictMode>,
    );
    expect(await screen.findByText("Alice")).toBeInTheDocument();
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
  });
});

// ---------------------------------------------------------------------------
// Row actions: write state, delete flow, edit drawer (record actions)
// ---------------------------------------------------------------------------

const toasts = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }));
vi.mock("@/hooks/use-toast", () => ({
  toast: vi.fn(),
  useToast: () => ({ toast: vi.fn() }),
  showSuccessToast: toasts.success,
  showInfoToast: vi.fn(),
  showErrorToast: toasts.error,
}));

vi.mock("@/lib/runtime-env", () => ({
  getRuntimeEnv: (key: string) => (key === "BLOCKS_X_BLOCKS_KEY" ? "key-123" : ""),
}));

const getMockData = vi.hoisted(() => vi.fn());
vi.mock("@/modules/data/data-gateway/services/configuration.service", () => ({
  configurationService: { getMockData },
}));

// The drawer's JSON fields use Monaco; none of these fixtures has one, but keep Monaco out of jsdom regardless.
vi.mock("@/modules/data/data-gateway/components/playground/monaco-editor", () => ({
  PlaygroundMonacoEditor: ({ path }: { path?: string }) => <textarea aria-label="JSON editor" data-path={path} readOnly />,
  usePlaygroundMonacoTheme: () => "light",
}));

const GATEWAY = `${window.location.origin}/api/data/gateway`;
const fetchMock = vi.fn();

const scalar = (name: string): Ref => ({ kind: "SCALAR", name, ofType: null });

/**
 * `Query.getUsers → UserList { items: [User], totalCount }`, `User` with the given fields and, unless left out,
 * `UserUpdateInput` with the given input fields.
 */
function recordIntrospection({
  userFields = ["ItemId", "name", "email", "CreatedDate"],
  updateFields = ["name", "email"] as string[] | null,
  listField = "getUsers",
}: { userFields?: string[]; updateFields?: string[] | null; listField?: string } = {}) {
  const types: unknown[] = [
    { kind: "OBJECT", name: "Query", fields: [gqlField(listField, objectRef("UserList"))] },
    {
      kind: "OBJECT",
      name: "UserList",
      fields: [gqlField("items", listRef(objectRef("User"))), gqlField("totalCount", scalar("Int"))],
    },
    {
      kind: "OBJECT",
      name: "User",
      fields: userFields.map((name) => gqlField(name, name === "CreatedDate" ? scalar("DateTime") : scalarRef)),
    },
    scalar("String"),
    scalar("Int"),
    scalar("DateTime"),
  ];
  if (updateFields) {
    types.push({
      kind: "INPUT_OBJECT",
      name: "UserUpdateInput",
      inputFields: updateFields.map((name) => ({ name, type: scalarRef })),
    });
  }
  return { data: { __schema: { queryType: { name: "Query" }, types } } };
}

const recordFields = [
  { name: "ItemId", isArray: false },
  { name: "name", isArray: false },
  { name: "email", isArray: false },
];

const OK_INTROSPECTION = recordIntrospection();
const NO_UPDATE_INPUT = recordIntrospection({ updateFields: null });
const NOT_ON_GATEWAY = recordIntrospection({ listField: "getOrders" });

const ALICE = { ItemId: "a1", name: "Alice", email: "alice@example.com" };
const BOB = { ItemId: "b2", name: "Bob", email: "bob@example.com" };

function renderRecordTab(overrides: Partial<TabProps> = {}) {
  const props: TabProps = {
    schemaName: "User",
    fields: recordFields,
    previewData: {},
    rawIntrospection: OK_INTROSPECTION,
    isLive: true,
    ...overrides,
  };
  const view = render(
    <TooltipProvider>
      <SchemaDataTab {...props} />
    </TooltipProvider>,
  );
  const rerender = (next: Partial<TabProps>) =>
    view.rerender(
      <TooltipProvider>
        <SchemaDataTab {...props} {...next} />
      </TooltipProvider>,
    );
  return { ...view, rerender };
}

const reply = (status: number, body = "", contentType = "application/json") =>
  new Response(body, { status, headers: { "Content-Type": contentType } });
const problem = (status: number, detail: string, extra: Record<string, unknown> = {}) =>
  reply(status, JSON.stringify({ status, title: "Error", detail, ...extra }), "application/problem+json");

const menuTrigger = (row: number) => screen.getByRole("button", { name: `Actions for row ${row}` });
const deleteDialog = () => screen.queryByRole("dialog", { name: "Delete this record?" });

async function chooseRowAction(user: ReturnType<typeof userEvent.setup>, row: number, action: "Edit" | "Delete") {
  await user.click(menuTrigger(row));
  await user.click(await screen.findByRole("menuitem", { name: action }));
}

const REASONS = {
  noItemId: "This record has no ItemId.",
  notLive: "This schema isn't in the published version. Publish it to edit or delete records.",
  nothingPublished: "Nothing is published for this schema yet. Publish it to edit or delete records.",
  notOnGateway: "The published schema doesn't include this schema yet.",
  loading: "Loading the published schema…",
  unavailable:
    "The published schema couldn't be loaded, so records can't be edited. Reload the page to try again.",
};

type Expected = { edit: boolean; del: boolean; reason?: string };

/** Opens row 1's menu, checks both items and the reason, clicks the disabled ones, then closes it with Esc. */
async function expectMenuState(user: ReturnType<typeof userEvent.setup>, expected: Expected, row = 1) {
  await user.click(menuTrigger(row));
  const menu = await screen.findByRole("menu");
  const edit = within(menu).getByRole("menuitem", { name: "Edit" });
  const del = within(menu).getByRole("menuitem", { name: "Delete" });
  for (const [item, enabled] of [
    [edit, expected.edit],
    [del, expected.del],
  ] as const) {
    if (enabled) {
      expect(item).not.toHaveAttribute("aria-disabled");
    } else {
      expect(item).toHaveAttribute("aria-disabled", "true");
      expect(item).toHaveAccessibleDescription(expected.reason!);
      await user.click(item);
    }
  }
  if (expected.reason) {
    expect(within(menu).getByText(expected.reason)).toBeInTheDocument();
  } else {
    expect(menu.querySelector("p")).toBeNull();
  }
  await user.keyboard("{Escape}");
  await waitFor(() => expect(screen.queryByRole("menu")).not.toBeInTheDocument());
  // Disabled items send nothing and open nothing (C7, C8).
  expect(fetchMock).not.toHaveBeenCalled();
  expect(deleteDialog()).not.toBeInTheDocument();
}

describe("SchemaDataTab record actions", () => {
  beforeEach(() => {
    executeGraphQL.mockReset();
    executeGraphQL.mockResolvedValue(rowsResponse([ALICE, BOB]));
    projection.fields = ["name"];
    fetchMock.mockReset();
    getMockData.mockReset();
    toasts.success.mockReset();
    toasts.error.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it("C16/perf 1: loading the tab sends only the list query and no REST call", async () => {
    renderRecordTab();
    expect(await screen.findByText("Alice")).toBeInTheDocument();
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    expect(lastQuery()).toContain("getUsers(");
    expect(fetchMock).not.toHaveBeenCalled();
    // The menu is rendered per row, but nothing is requested until an action is used.
    expect(screen.getAllByRole("button", { name: /Actions for row/ })).toHaveLength(2);
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });

  it("H2: the list view has a row menu and the JSON view none", async () => {
    const user = userEvent.setup();
    renderRecordTab();
    await screen.findByText("Alice");
    await user.click(screen.getByRole("button", { name: "List view" }));
    expect(await screen.findAllByRole("button", { name: /Actions for row/ })).toHaveLength(2);
    await user.click(screen.getByRole("button", { name: "JSON view" }));
    await screen.findByText("#1");
    expect(screen.queryByRole("button", { name: /Actions for row/ })).not.toBeInTheDocument();
  });

  // -------------------------------------------------------------------------
  // Write-state truth table (spec §4): isLive × published shape × unpublished changes
  // -------------------------------------------------------------------------

  type ShapeCase = "ok" | "unavailable" | "unavailable-after-wait" | "pending" | "not-on-gateway";

  /**
   * Renders the tab in the given published-shape state with rows on screen. "pending" can't have rows on the first
   * load (the tab waits for the introspection), so the rows load first and the introspection then becomes pending
   * again, which is the state the menu reads (`isWaitingForIntrospection`). "unavailable-after-wait" uses fake timers
   * to let the 15 s wait expire with no introspection.
   */
  async function renderInShape(shape: ShapeCase, props: Partial<TabProps>) {
    if (shape === "unavailable-after-wait") {
      vi.useFakeTimers();
      const view = renderRecordTab({ ...props, rawIntrospection: undefined, introspectionPending: true });
      expect(executeGraphQL).not.toHaveBeenCalled();
      act(() => {
        vi.advanceTimersByTime(15_000);
      });
      vi.useRealTimers();
      await screen.findByText("Alice");
      return view;
    }
    if (shape === "pending") {
      const view = renderRecordTab({ ...props, rawIntrospection: undefined, introspectionPending: false });
      await screen.findByText("Alice");
      view.rerender({ rawIntrospection: undefined, introspectionPending: true });
      return view;
    }
    const rawIntrospection = {
      ok: OK_INTROSPECTION,
      unavailable: NO_UPDATE_INPUT,
      "not-on-gateway": NOT_ON_GATEWAY,
    }[shape];
    const view = renderRecordTab({ ...props, rawIntrospection });
    await screen.findByText("Alice");
    return view;
  }

  /** isLive null/absent = the server can't tell; the published introspection then decides (#55 rework). */
  function expectedFor(isLive: boolean | null | undefined, shape: ShapeCase): Expected {
    if (isLive === false) return { edit: false, del: false, reason: REASONS.notLive };
    const known = isLive === true;
    switch (shape) {
      case "ok":
        return { edit: true, del: true };
      case "not-on-gateway":
        return { edit: false, del: false, reason: known ? REASONS.notOnGateway : REASONS.nothingPublished };
      case "pending":
        return { edit: false, del: known, reason: REASONS.loading };
      default:
        return { edit: false, del: known, reason: REASONS.unavailable };
    }
  }

  const LIVE_STATES = [true, false, null, undefined] as const;
  const SHAPES: ShapeCase[] = ["ok", "unavailable", "unavailable-after-wait", "pending", "not-on-gateway"];
  const truthTable = LIVE_STATES.flatMap((isLive) =>
    SHAPES.flatMap((shape) => [false, true].map((hasUnpublishedChanges) => ({ isLive, shape, hasUnpublishedChanges }))),
  );

  it.each(truthTable)(
    "C7/C8/C9/H17: isLive=$isLive, shape=$shape, unpublished=$hasUnpublishedChanges",
    async ({ isLive, shape, hasUnpublishedChanges }) => {
      const user = userEvent.setup();
      await renderInShape(shape, { isLive, hasUnpublishedChanges });
      await expectMenuState(user, expectedFor(isLive, shape));
    },
  );

  it.each([null, undefined])(
    "regression (#55 comment 7157827187): isLive=%s (server can't tell) with the entity on the published gateway enables Edit and Delete",
    async (isLive) => {
      const user = userEvent.setup();
      await renderInShape("ok", { isLive });
      await expectMenuState(user, { edit: true, del: true });
    },
  );

  it("C9: Edit turns on once a usable introspection arrives after the pending state", async () => {
    const user = userEvent.setup();
    const view = await renderInShape("pending", {});
    await expectMenuState(user, { edit: false, del: true, reason: REASONS.loading });
    view.rerender({ rawIntrospection: OK_INTROSPECTION, introspectionPending: false });
    await expectMenuState(user, { edit: true, del: true });
  });

  it("C9: Delete still works while the published shape is unavailable", async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(reply(200, '{"acknowledged":true,"itemId":"a1"}'));
    renderRecordTab({ rawIntrospection: undefined });
    await screen.findByText("Alice");
    await chooseRowAction(user, 1, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(toasts.success).toHaveBeenCalledWith({ description: "Record deleted" }));
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(fetchMock.mock.calls[0][0]).toBe(`${GATEWAY}/User/a1`);
  });

  it("C15: a row without ItemId has both items disabled with its reason, even when writes are allowed", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "NoId" }, BOB]));
    renderRecordTab({ hasUnpublishedChanges: true });
    await screen.findByText("NoId");
    await expectMenuState(user, { edit: false, del: false, reason: REASONS.noItemId }, 1);
    await expectMenuState(user, { edit: true, del: true }, 2);
  });

  it("C15: a numeric ItemId is usable", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([{ ItemId: 7, name: "Seven" }]));
    fetchMock.mockResolvedValue(reply(200, '{"acknowledged":true,"itemId":"7"}'));
    renderRecordTab();
    await screen.findByText("Seven");
    await chooseRowAction(user, 1, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    expect(fetchMock.mock.calls[0][0]).toBe(`${GATEWAY}/User/7`);
  });

  // -------------------------------------------------------------------------
  // Delete flow
  // -------------------------------------------------------------------------

  it("H9/H10: confirming sends one DELETE with no query and no body, toasts and refetches the same page once", async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(reply(200, '{"acknowledged":true,"itemId":"a1"}'));
    renderRecordTab();
    await screen.findByText("Alice");
    const firstQuery = lastQuery();

    await chooseRowAction(user, 1, "Delete");
    const dialog = await screen.findByRole("dialog", { name: "Delete this record?" });
    expect(dialog).toHaveTextContent(/archived/);
    expect(dialog).toHaveTextContent(/can't be restored/);
    expect(fetchMock).not.toHaveBeenCalled();

    executeGraphQL.mockResolvedValue(rowsResponse([BOB]));
    await user.click(within(dialog).getByRole("button", { name: "Delete" }));

    await waitFor(() => expect(toasts.success).toHaveBeenCalledWith({ description: "Record deleted" }));
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit];
    expect(url).toBe(`${GATEWAY}/User/a1`);
    expect(url).not.toContain("?");
    expect(init.method).toBe("DELETE");
    expect(init.body).toBeUndefined();
    expect(JSON.stringify(init)).not.toContain("hardDelete");

    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    expect(lastQuery()).toBe(firstQuery);
    expect(lastQuery()).toContain("pageNo: 1");
    await waitFor(() => expect(screen.queryByText("Alice")).not.toBeInTheDocument());
    expect(screen.getByText("Bob")).toBeInTheDocument();
    expect(deleteDialog()).not.toBeInTheDocument();
    expect(toasts.error).not.toHaveBeenCalled();
  });

  it("H11: deleting the only row of page 2 refetches page 1", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockImplementation(({ query }: { query: string }) =>
      Promise.resolve(query.includes("pageNo: 2") ? rowsResponse([BOB], 11) : rowsResponse([ALICE], 11)),
    );
    fetchMock.mockResolvedValue(reply(200, '{"acknowledged":true,"itemId":"b2"}'));
    renderRecordTab();
    await screen.findByText("Alice");
    await user.click(screen.getByText("next-page"));
    await screen.findByText("Bob");
    expect(lastQuery()).toContain("pageNo: 2");
    const callsBefore = executeGraphQL.mock.calls.length;

    await chooseRowAction(user, 1, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));

    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(callsBefore + 1));
    expect(fetchMock.mock.calls[0][0]).toBe(`${GATEWAY}/User/b2`);
    expect(lastQuery()).toContain("pageNo: 1");
    expect(lastQuery()).not.toContain("pageNo: 2");
    expect(await screen.findByText("Alice")).toBeInTheDocument();
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(callsBefore + 1);
  });

  it("H11: deleting one of several rows on page 2 stays on page 2", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockImplementation(({ query }: { query: string }) =>
      Promise.resolve(query.includes("pageNo: 2") ? rowsResponse([ALICE, BOB], 12) : rowsResponse([ALICE], 12)),
    );
    fetchMock.mockResolvedValue(reply(200, '{"acknowledged":true,"itemId":"a1"}'));
    renderRecordTab();
    await screen.findByText("Alice");
    await user.click(screen.getByText("next-page"));
    await screen.findByText("Bob");
    const callsBefore = executeGraphQL.mock.calls.length;

    await chooseRowAction(user, 1, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(callsBefore + 1));
    expect(lastQuery()).toContain("pageNo: 2");
  });

  it("C3: a 404 shows the detail, closes the dialog and refetches once", async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(problem(404, "No record with this id was found."));
    renderRecordTab();
    await screen.findByText("Alice");

    await chooseRowAction(user, 1, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));

    await waitFor(() =>
      expect(toasts.error).toHaveBeenCalledWith({
        title: "Couldn't delete the record",
        errors: ["No record with this id was found."],
      }),
    );
    await waitFor(() => expect(deleteDialog()).not.toBeInTheDocument());
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(2);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(toasts.success).not.toHaveBeenCalled();
  });

  it("C5: a 500 shows the detail and trace id, keeps the dialog open and does not refetch", async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(problem(500, "Something failed.", { traceId: "trace-1" }));
    renderRecordTab();
    await screen.findByText("Alice");

    await chooseRowAction(user, 1, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));

    await waitFor(() =>
      expect(toasts.error).toHaveBeenCalledWith({
        title: "Couldn't delete the record",
        errors: ["Something failed.", "Trace ID: trace-1"],
      }),
    );
    const dialog = deleteDialog()!;
    expect(dialog).toBeInTheDocument();
    // The buttons are usable again once the request settled.
    expect(within(dialog).getByRole("button", { name: "Delete" })).toBeEnabled();
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("C6: no response shows the 'didn't complete' toast, refetches once and keeps the dialog", async () => {
    const user = userEvent.setup();
    fetchMock.mockRejectedValue(new TypeError("Failed to fetch"));
    renderRecordTab();
    await screen.findByText("Alice");

    await chooseRowAction(user, 1, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));

    await waitFor(() =>
      expect(toasts.error).toHaveBeenCalledWith({
        title: "Couldn't delete the record",
        errors: [
          "The request didn't complete. The list was refreshed; check whether the change was saved.",
        ],
      }),
    );
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(2);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(deleteDialog()).toBeInTheDocument();
  });

  it("C13: while the DELETE is pending both dialog buttons are disabled and a second click sends nothing", async () => {
    const user = userEvent.setup();
    const pending = deferred<Response>();
    fetchMock.mockReturnValue(pending.promise);
    renderRecordTab();
    await screen.findByText("Alice");

    await chooseRowAction(user, 1, "Delete");
    const dialog = deleteDialog()!;
    const confirm = within(dialog).getByRole("button", { name: "Delete" });
    await user.click(confirm);
    await waitFor(() => expect(confirm).toBeDisabled());
    expect(within(dialog).getByRole("button", { name: "Cancel" })).toBeDisabled();
    await user.click(confirm);
    await user.keyboard("{Escape}");
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(deleteDialog()).toBeInTheDocument();

    await act(async () => pending.resolve(reply(200, '{"acknowledged":true,"itemId":"a1"}')));
    await waitFor(() => expect(deleteDialog()).not.toBeInTheDocument());
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it("C18: cancelling the delete dialog sends nothing and returns focus to the row's menu button", async () => {
    const user = userEvent.setup();
    renderRecordTab();
    await screen.findByText("Alice");

    await chooseRowAction(user, 2, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(deleteDialog()).not.toBeInTheDocument());
    await waitFor(() => expect(menuTrigger(2)).toHaveFocus());
    expect(fetchMock).not.toHaveBeenCalled();
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
  });

  it("C18: after a delete removes the row, focus moves to the content container", async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(reply(200, '{"acknowledged":true,"itemId":"b2"}'));
    renderRecordTab();
    await screen.findByText("Bob");

    executeGraphQL.mockResolvedValue(rowsResponse([ALICE]));
    await chooseRowAction(user, 2, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(screen.queryByText("Bob")).not.toBeInTheDocument());
    await waitFor(() => expect(document.activeElement).toHaveAttribute("tabindex", "-1"));
    expect(screen.queryByRole("button", { name: "Actions for row 2" })).not.toBeInTheDocument();
  });

  it("C18: after a 404 delete reloads the list with the row still there, focus returns to that row's menu", async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(reply(404, problem(404, "No record with this id was found.")));
    renderRecordTab();
    await screen.findByText("Bob");

    await chooseRowAction(user, 2, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(deleteDialog()).not.toBeInTheDocument());
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(menuTrigger(2)).toHaveFocus());
  });

  it("a schema switch closes an open delete dialog, so no write goes to the other entity", async () => {
    const user = userEvent.setup();
    const view = renderRecordTab();
    await screen.findByText("Bob");

    await chooseRowAction(user, 2, "Delete");
    expect(deleteDialog()).toBeInTheDocument();
    view.rerender({ schemaName: "Order" });
    await waitFor(() => expect(deleteDialog()).not.toBeInTheDocument());
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it("C15: an id that can't be encoded (lone surrogate) shows the id toast and sends nothing", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([{ ItemId: "a\uD800", name: "Odd" }]));
    renderRecordTab();
    await screen.findByText("Odd");

    await chooseRowAction(user, 1, "Delete");
    expect(deleteDialog()).not.toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalled();
    expect(toasts.error).toHaveBeenCalledWith(
      expect.objectContaining({ errors: ["This record's id can't be used in a request."] }),
    );
  });

  // -------------------------------------------------------------------------
  // Unsafe ids and hidden ItemId
  // -------------------------------------------------------------------------

  it("C15: an unsafe id shows the 'id can't be used' toast on Edit and Delete and sends nothing", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([{ ItemId: "..", name: "Dots" }]));
    renderRecordTab();
    await screen.findByText("Dots");

    await chooseRowAction(user, 1, "Edit");
    await waitFor(() =>
      expect(toasts.error).toHaveBeenCalledWith({
        title: "Couldn't use this record",
        errors: ["This record's id can't be used in a request."],
      }),
    );
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();

    await chooseRowAction(user, 1, "Delete");
    await waitFor(() => expect(toasts.error).toHaveBeenCalledTimes(2));
    expect(deleteDialog()).not.toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalled();
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
  });

  it("H12: a projection without ItemId still selects it, hides it as a column and keeps the row actions working", async () => {
    const user = userEvent.setup();
    projection.fields = ["name"];
    fetchMock.mockResolvedValue(reply(200, '{"acknowledged":true,"itemId":"a1"}'));
    renderRecordTab();
    await screen.findByText("Alice");
    expect(screen.getAllByRole("columnheader").map((h) => h.textContent?.trim())).toEqual([
      "#",
      "Actions",
      "ItemId",
      "name",
      "email",
    ]);

    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice", ItemId: "a1" }, { name: "Bob", ItemId: "b2" }]));
    await user.click(screen.getByText("apply-projection"));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    expect(selectedNames(lastQuery())).toEqual(["ItemId", "name"]);
    await waitFor(() =>
      expect(screen.getAllByRole("columnheader").map((h) => h.textContent?.trim())).toEqual(["#", "Actions", "name"]),
    );
    expect(screen.queryByText("a1")).not.toBeInTheDocument();

    // The list and JSON views hide it too.
    await user.click(screen.getByRole("button", { name: "List view" }));
    await screen.findAllByRole("button", { name: /Actions for row/ });
    expect(screen.queryByText("ItemId")).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "JSON view" }));
    await screen.findByText("#1");
    expect(screen.queryByText(/"ItemId"/)).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Table view" }));
    await screen.findByText("Alice");

    await chooseRowAction(user, 1, "Delete");
    await user.click(within(deleteDialog()!).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    expect(fetchMock.mock.calls[0][0]).toBe(`${GATEWAY}/User/a1`);
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(3));
    expect(selectedNames(lastQuery())).toEqual(["ItemId", "name"]);
  });

  it("H12: the form-built query also adds ItemId to a projection that leaves it out", async () => {
    const user = userEvent.setup();
    projection.fields = ["name"];
    renderRecordTab({ rawIntrospection: undefined });
    await screen.findByText("Alice");
    await user.click(screen.getByText("apply-projection"));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    expect(selectedNames(lastQuery())).toEqual(["ItemId", "name"]);
  });

  it("H12: a projection that keeps ItemId shows it as a column", async () => {
    const user = userEvent.setup();
    projection.fields = ["ItemId", "name"];
    renderRecordTab();
    await screen.findByText("Alice");
    executeGraphQL.mockResolvedValue(rowsResponse([{ ItemId: "a1", name: "Alice" }]));
    await user.click(screen.getByText("apply-projection"));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    await waitFor(() =>
      expect(screen.getAllByRole("columnheader").map((h) => h.textContent?.trim())).toEqual([
        "#",
        "Actions",
        "ItemId",
        "name",
      ]),
    );
  });

  // -------------------------------------------------------------------------
  // Edit drawer
  // -------------------------------------------------------------------------

  it("H3/H17/H20: Edit opens the lazy drawer with one GET, and a re-seeded introspection rebuilds the next drawer", async () => {
    const user = userEvent.setup();
    fetchMock.mockImplementation(() =>
      Promise.resolve(reply(200, '{"ItemId":"a1","name":"Alice","age":"30","CreatedDate":"2024-01-02T03:04:05Z"}')),
    );
    const view = renderRecordTab({ piiFieldNames: new Set(["email"]), hasUnpublishedChanges: true });
    await screen.findByText("Alice");

    await chooseRowAction(user, 1, "Edit");
    const drawer = await screen.findByRole("dialog", { name: "Edit record" });
    await within(drawer).findByLabelText(/^name/);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [url, init] = fetchMock.mock.calls[0] as [string, RequestInit];
    expect(init.method).toBe("GET");
    const parsed = new URL(url);
    expect(`${parsed.origin}${parsed.pathname}`).toBe(`${GATEWAY}/User/a1`);
    // PII is never selected.
    expect(parsed.searchParams.get("select")?.split(",")).toEqual(["ItemId", "name", "CreatedDate"]);
    expect(within(drawer).getByText("a1")).toBeInTheDocument();
    expect(within(drawer).getByText(/Fields come from the published schema/)).toBeInTheDocument();
    expect(within(drawer).getByLabelText(/^name/)).toHaveValue("Alice");
    expect(within(drawer).getByLabelText(/^email/)).toHaveAttribute("type", "password");
    expect(within(drawer).queryByLabelText(/^age/)).not.toBeInTheDocument();
    expect(executeGraphQL).toHaveBeenCalledTimes(1);

    await user.click(within(drawer).getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Edit record" })).not.toBeInTheDocument());

    // A publish in this session re-seeds the introspection with a new UpdateInput field.
    view.rerender({
      piiFieldNames: new Set(["email"]),
      hasUnpublishedChanges: false,
      rawIntrospection: recordIntrospection({
        userFields: ["ItemId", "name", "email", "age", "CreatedDate"],
        updateFields: ["name", "email", "age"],
      }),
    });

    await chooseRowAction(user, 1, "Edit");
    const next = await screen.findByRole("dialog", { name: "Edit record" });
    expect(await within(next).findByLabelText(/^age/)).toHaveValue("30");
    expect(within(next).queryByText(/Fields come from the published schema/)).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(2);
    const nextUrl = new URL(fetchMock.mock.calls[1][0] as string);
    expect(nextUrl.searchParams.get("select")?.split(",")).toEqual(["ItemId", "name", "age", "CreatedDate"]);
  });

  it("C18: closing the drawer returns focus to the row's menu button", async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(reply(200, '{"ItemId":"b2","name":"Bob"}'));
    renderRecordTab();
    await screen.findByText("Bob");

    await chooseRowAction(user, 2, "Edit");
    const drawer = await screen.findByRole("dialog", { name: "Edit record" });
    await within(drawer).findByLabelText(/^name/);
    await user.click(within(drawer).getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Edit record" })).not.toBeInTheDocument());
    await waitFor(() => expect(menuTrigger(2)).toHaveFocus());
  });

  it("C3: a 404 on the drawer's GET closes it and refetches the list once", async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(problem(404, "No record with this id was found."));
    renderRecordTab();
    await screen.findByText("Alice");

    await chooseRowAction(user, 1, "Edit");
    await waitFor(() => expect(toasts.error).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Edit record" })).not.toBeInTheDocument());
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });
});

// ---------------------------------------------------------------------------
// #144: the form-built query selects the access lists; a rejected list query shows an error
// ---------------------------------------------------------------------------

const ACCESS_NAMES = ["Create", "Read", "Update", "Delete"] as const;
const accessFields = [
  { name: "ItemId", isArray: false, type: "String" },
  { name: "name", isArray: false, type: "String" },
  ...ACCESS_NAMES.map((name) => ({ name, isArray: false, type: "OperationAccess" })),
];
/** What `use-schema-preview` gives the access fields without a child schema for their type. */
const placeholderPreview: Record<string, unknown> = {
  ItemId: "string",
  name: "string",
  ...Object.fromEntries(ACCESS_NAMES.map((name) => [name, "operationaccess"])),
};
const accessBlock = (name: string) => `      ${name} {\n        Roles\n        UserIds\n        Permissions\n      }`;
/** Whether the query selects `name` at the top level without a selection set. */
const hasBareLine = (query: string, name: string) => query.split("\n").includes(`      ${name}`);
/** The top-level names of a sent query, without the closing braces of nested selections. */
const topNames = (query: string) => selectedNames(query).filter((name) => name !== "}");

const ACCESS_SDL = `
  type Query { getUsers(input: UserInput): UserResult }
  input UserInput { pageNo: Int pageSize: Int filter: String sort: String }
  type UserResult { totalCount: Int items: [User] }
  type OperationAccess { Roles: [String] UserIds: [String] Permissions: [String] }
  type User {
    ItemId: String
    name: String
    Create: OperationAccess
    Read: OperationAccess
    Update: OperationAccess
    Delete: OperationAccess
  }
`;
/** The gateway's introspection result for ACCESS_SDL, with `OperationAccess` as an OBJECT type. */
const accessIntrospection = () => ({ data: introspectionFromSchema(buildSchema(ACCESS_SDL)) });

const COMPOSITE_ERRORS = [
  { message: "A composite type always needs to specify a selection set.", locations: [{ line: 18, column: 7 }] },
];
const GENERIC_LINE = "The gateway couldn't run the list query.";
const detailsOf = (toggle: HTMLElement) => document.getElementById(toggle.getAttribute("aria-controls")!)!;

describe("SchemaDataTab #144 fallback access lists and list-query errors", () => {
  beforeEach(() => {
    executeGraphQL.mockReset();
    executeGraphQL.mockResolvedValue(rowsResponse([]));
    projection.fields = ["name"];
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  // ---- The access lists in the form-built query ------------------------------------------

  it("H1: selects Create/Read/Update/Delete with { Roles UserIds Permissions } without introspection", async () => {
    renderDataTab({ fields: accessFields, previewData: placeholderPreview, rawIntrospection: undefined });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    const query = lastQuery();
    for (const name of ACCESS_NAMES) {
      expect(query).toContain(accessBlock(name));
      expect(hasBareLine(query, name)).toBe(false);
    }
    expect(topNames(query)).toEqual(["ItemId", "name", ...ACCESS_NAMES]);
  });

  it("H2: selects the same nested access lists before the schema list has loaded", async () => {
    renderDataTab({ fields: accessFields, previewData: placeholderPreview, rawIntrospection: undefined });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    const withPlaceholders = lastQuery();
    cleanup();

    executeGraphQL.mockClear();
    renderDataTab({ fields: accessFields, previewData: {}, rawIntrospection: undefined });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    for (const name of ACCESS_NAMES) expect(lastQuery()).toContain(accessBlock(name));
    expect(lastQuery()).toBe(withPlaceholders);
  });

  it("H2/C8: an expired introspection wait queries once with the nested access lists", async () => {
    vi.useFakeTimers();
    renderDataTab({
      fields: accessFields,
      previewData: placeholderPreview,
      rawIntrospection: undefined,
      introspectionPending: true,
    });
    await act(async () => {});
    expect(executeGraphQL).not.toHaveBeenCalled();
    await act(async () => {
      vi.advanceTimersByTime(INTROSPECTION_WAIT_MS);
    });
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    for (const name of ACCESS_NAMES) expect(lastQuery()).toContain(accessBlock(name));
  });

  it("H3: a projection of an access field selects it nested, plus ItemId", async () => {
    const user = userEvent.setup();
    projection.fields = ["Create"];
    renderDataTab({ fields: accessFields, previewData: placeholderPreview, rawIntrospection: undefined });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    await user.click(screen.getByText("apply-projection"));
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));
    expect(topNames(lastQuery())).toEqual(["ItemId", "Create"]);
    expect(lastQuery()).toContain(accessBlock("Create"));
  });

  it("H4: the form-built query validates against a schema where OperationAccess is an object type", async () => {
    renderDataTab({ fields: accessFields, previewData: placeholderPreview, rawIntrospection: undefined });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    const schema = buildClientSchema(accessIntrospection().data);
    expect(validate(schema, parse(lastQuery()))).toEqual([]);
  });

  it("H12: the query built from introspection is unchanged", async () => {
    // `age` is not on the published type: only the resolved path leaves it out, so this proves that path ran.
    renderDataTab({
      fields: [...accessFields, { name: "age", isArray: false, type: "String" }],
      previewData: placeholderPreview,
      rawIntrospection: accessIntrospection(),
    });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    expect(lastQuery()).toBe(
      [
        "query {",
        "  getUsers(",
        "    input: {",
        "      pageNo: 1",
        "      pageSize: 10",
        "    }",
        "  ) {",
        "    totalCount",
        "    items {",
        "      ItemId",
        "      name",
        ...ACCESS_NAMES.map(accessBlock),
        "    }",
        "  }",
        "}",
      ].join("\n"),
    );
  });

  it("C9: keeps the project's own OperationAccess shape and leaves other OperationAccess fields bare", async () => {
    renderDataTab({
      fields: [...accessFields, { name: "Approvers", isArray: false, type: "OperationAccess" }],
      previewData: { ...placeholderPreview, Create: { Roles: ["string"], Custom: "string" }, Approvers: "operationaccess" },
      rawIntrospection: undefined,
    });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    const query = lastQuery();
    expect(query).toContain("      Create {\n        Roles\n        Custom\n      }");
    expect(query).toContain(accessBlock("Read"));
    expect(hasBareLine(query, "Approvers")).toBe(true);
  });

  it("C9: does not mutate the preview data it is given", async () => {
    const previewData = { ...placeholderPreview };
    renderDataTab({ fields: accessFields, previewData, rawIntrospection: undefined });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    expect(previewData).toEqual(placeholderPreview);
  });

  // ---- A list response with GraphQL errors and no list data -------------------------------

  it("H6/H7/C1: shows the generic error line with keyboard-operable details, never the empty state", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue({ errors: COMPOSITE_ERRORS });
    renderDataTab({ rawIntrospection: undefined });

    expect(await screen.findByText("Failed to fetch data")).toBeInTheDocument();
    expect(screen.getByText(GENERIC_LINE)).toHaveClass("mt-1", "max-w-md", "text-xs", "text-muted-foreground");
    expect(screen.queryByText("No data found")).not.toBeInTheDocument();
    expect(screen.queryByText("next-page")).not.toBeInTheDocument();
    expect(screen.queryByRole("status")).not.toBeInTheDocument();

    const toggle = screen.getByRole("button", { name: "Show details" });
    const details = detailsOf(toggle);
    expect(toggle).toHaveAttribute("aria-expanded", "false");
    expect(details).not.toBeVisible();
    expect(details.textContent).toBe(JSON.stringify(COMPOSITE_ERRORS));

    toggle.focus();
    await user.keyboard("{Enter}");
    expect(toggle).toHaveAttribute("aria-expanded", "true");
    expect(toggle).toHaveTextContent("Hide details");
    expect(details).toBeVisible();

    await user.keyboard(" ");
    expect(toggle).toHaveAttribute("aria-expanded", "false");
    expect(details).not.toBeVisible();

    await user.click(toggle);
    expect(toggle).toHaveAttribute("aria-expanded", "true");
  });

  it.each([
    ["data: null", { data: null, errors: COMPOSITE_ERRORS }],
    ["getUsers: null", { data: { getUsers: null }, errors: COMPOSITE_ERRORS }],
  ])("C2: treats %s with errors like a response without data", async (_label, body) => {
    executeGraphQL.mockResolvedValue(body);
    renderDataTab({ rawIntrospection: undefined });
    expect(await screen.findByText(GENERIC_LINE)).toBeInTheDocument();
    expect(screen.queryByText("No data found")).not.toBeInTheDocument();
    expect(detailsOf(screen.getByRole("button", { name: "Show details" })).textContent).toBe(
      JSON.stringify(COMPOSITE_ERRORS),
    );
  });

  it("H8: shows the not-live message when the only error is the missing list field on Query", async () => {
    const errors = [{ message: "Field `getUsers` does not exist on type `Query`." }];
    executeGraphQL.mockResolvedValue({ errors });
    renderDataTab({ rawIntrospection: undefined });
    expect(
      await screen.findByText("This schema isn't in the live version yet. Publish it, then refresh."),
    ).toBeInTheDocument();
    expect(screen.queryByText(GENERIC_LINE)).not.toBeInTheDocument();
    expect(detailsOf(screen.getByRole("button", { name: "Show details" })).textContent).toBe(JSON.stringify(errors));
  });

  it("H9: lists each missing field and type once, in order", async () => {
    const errors = [
      { message: "Field `StartTimeUtc` does not exist on type `Attendance`." },
      { message: "Field `Start` does not exist on type `AttendanceBreak`." },
      { message: "Field `Start` does not exist on type `AttendanceBreak`." },
    ];
    executeGraphQL.mockResolvedValue({ data: { getUsers: null }, errors });
    renderDataTab({ rawIntrospection: undefined });
    expect(await screen.findByText("The live version doesn't have these fields yet:")).toBeInTheDocument();
    expect(screen.getAllByRole("listitem").map((li) => li.textContent)).toEqual([
      "StartTimeUtc (on Attendance)",
      "Start (on AttendanceBreak)",
    ]);
    expect(screen.getByText("Publish the schema, then refresh.")).toBeInTheDocument();
    expect(detailsOf(screen.getByRole("button", { name: "Show details" })).textContent).toBe(JSON.stringify(errors));
  });

  it("C3: a mixed error list in a 200 shows the generic line with details", async () => {
    const errors = [{ message: "Field `X` does not exist on type `A`." }, { message: "Unexpected Execution Error" }];
    executeGraphQL.mockResolvedValue({ errors });
    renderDataTab({ rawIntrospection: undefined });
    expect(await screen.findByText(GENERIC_LINE)).toBeInTheDocument();
    expect(detailsOf(screen.getByRole("button", { name: "Show details" })).textContent).toBe(JSON.stringify(errors));
    expect(screen.queryByText(errors[1].message)).not.toBeInTheDocument();
  });

  it("H10: shows the rows and the pagination when a 200 has both rows and errors", async () => {
    executeGraphQL.mockResolvedValue({ ...rowsResponse([{ name: "Alice" }]), errors: [{ message: "x" }] });
    renderDataTab({ rawIntrospection: undefined });
    expect(await screen.findByText("Alice")).toBeInTheDocument();
    expect(screen.getByText("next-page")).toBeInTheDocument();
    expect(screen.queryByText("Failed to fetch data")).not.toBeInTheDocument();
  });

  it.each([
    ["no list data", { data: {} }],
    ["empty errors", { data: {}, errors: [] }],
    ["errors not an array", { errors: "x" }],
    ["no body", null],
  ])("C5: keeps the empty state for %s", async (_label, body) => {
    executeGraphQL.mockResolvedValue(body);
    renderDataTab({ rawIntrospection: undefined });
    expect(await screen.findByText("No data found")).toBeInTheDocument();
    expect(screen.queryByText("Failed to fetch data")).not.toBeInTheDocument();
  });

  it("C6: renders HTML-like gateway text literally", async () => {
    const user = userEvent.setup();
    const errors = [{ message: "Bad <b>x</b> query" }];
    executeGraphQL.mockResolvedValue({ errors });
    const { container } = renderDataTab({ rawIntrospection: undefined });
    await screen.findByText(GENERIC_LINE);
    await user.click(screen.getByRole("button", { name: "Show details" }));
    expect(detailsOf(screen.getByRole("button", { name: "Hide details" })).textContent).toContain("<b>x</b>");
    expect(container.querySelector("b")).toBeNull();
  });

  // ---- No loop, recovery, stale responses -------------------------------------------------

  it("C7/H11: the error state sends nothing on its own; each user action sends exactly one query", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue({ errors: COMPOSITE_ERRORS });
    const { rerender } = renderDataTab({ fields: accessFields, previewData: placeholderPreview, rawIntrospection: undefined });
    await screen.findByText(GENERIC_LINE);
    expect(executeGraphQL).toHaveBeenCalledTimes(1);

    rerender({ fields: [...accessFields], previewData: { ...placeholderPreview } });
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(1);

    // The pagination is hidden with the error (showPagination requires !error), so paging is not offered here.
    expect(screen.queryByText("next-page")).not.toBeInTheDocument();
    let calls = 1;
    for (const action of ["apply-filter", "apply-projection", "apply-sort", "reset-all"]) {
      await user.click(screen.getByText(action));
      calls += 1;
      await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(calls));
      expect(await screen.findByText(GENERIC_LINE)).toBeInTheDocument();
    }
    await act(async () => {});
    expect(executeGraphQL).toHaveBeenCalledTimes(calls);

    executeGraphQL.mockResolvedValue(rowsResponse([{ name: "Alice" }]));
    await user.click(screen.getByRole("button", { name: "Refresh data" }));
    expect(await screen.findByText("Alice")).toBeInTheDocument();
    expect(executeGraphQL).toHaveBeenCalledTimes(calls + 1);
    expect(screen.queryByText("Failed to fetch data")).not.toBeInTheDocument();
  });

  it("C12: ignores an older request's 200 errors after a newer success", async () => {
    const user = userEvent.setup();
    const first = deferred<unknown>();
    executeGraphQL.mockReturnValueOnce(first.promise).mockResolvedValueOnce(rowsResponse([{ name: "Newer" }]));
    renderDataTab({ rawIntrospection: undefined });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    await user.click(screen.getByText("apply-filter"));
    expect(await screen.findByText("Newer")).toBeInTheDocument();

    await act(async () => first.resolve({ errors: COMPOSITE_ERRORS }));
    expect(screen.queryByText("Failed to fetch data")).not.toBeInTheDocument();
    expect(screen.getByText("Newer")).toBeInTheDocument();
  });

  it("C12: ignores 200 errors that settle after a schema switch", async () => {
    const first = deferred<unknown>();
    executeGraphQL.mockReturnValueOnce(first.promise).mockReturnValueOnce(new Promise(() => {}));
    const { rerender, container } = renderDataTab({ rawIntrospection: undefined });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    rerender({ schemaName: "Account" });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(2));

    await act(async () => first.resolve({ errors: COMPOSITE_ERRORS }));
    expect(screen.queryByText("Failed to fetch data")).not.toBeInTheDocument();
    expect(hasSkeleton(container)).toBe(true);
  });

  it("C12: ignores 200 errors that settle after unmount", async () => {
    const first = deferred<unknown>();
    executeGraphQL.mockReturnValueOnce(first.promise);
    const consoleError = vi.spyOn(console, "error");
    const { unmount } = renderDataTab({ rawIntrospection: undefined });
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalledTimes(1));
    unmount();
    await act(async () => first.resolve({ errors: COMPOSITE_ERRORS }));
    expect(screen.queryByText("Failed to fetch data")).not.toBeInTheDocument();
    expect(consoleError).not.toHaveBeenCalled();
  });

  // ---- Row actions on rows loaded through the form-built query ---------------------------

  it("H13/C11/C13: rows from the form-built query keep Edit disabled with its reason and Delete enabled, with no REST call", async () => {
    const user = userEvent.setup();
    executeGraphQL.mockResolvedValue(rowsResponse([ALICE, BOB]));
    renderRecordTab({
      fields: [...recordFields, ...accessFields.filter((f) => f.type === "OperationAccess")],
      rawIntrospection: undefined,
    });
    await screen.findByText("Alice");
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
    for (const name of ACCESS_NAMES) expect(lastQuery()).toContain(accessBlock(name));
    expect(fetchMock).not.toHaveBeenCalled();
    await expectMenuState(user, { edit: false, del: true, reason: REASONS.unavailable });
    expect(executeGraphQL).toHaveBeenCalledTimes(1);
  });
});

describe("SchemaDataTab Export data button (#346)", () => {
  const exportButton = () => screen.getByRole("button", { name: "Export data" });

  beforeEach(async () => {
    executeGraphQL.mockReset();
    exportSchemaData.mockReset();
    // The button records the token's project, so the impersonation state must be known.
    const { useImpersonateStore } = await import("@seliseblocks/genesis-os");
    useImpersonateStore.setState({
      isInitialized: true,
      isImpersonated: true,
      impersonatedTenantId: "p1",
      originalTenantId: "root",
      detachedReason: null,
    });
  });

  it("is enabled once records loaded, immediately before Refresh, and sends nothing until clicked (H1, §5 a)", async () => {
    executeGraphQL.mockResolvedValue({
      data: { getUsers: { items: [{ name: "Alice" }], totalCount: 1 } },
    });
    renderTab();
    expect(await screen.findByText("Alice")).toBeInTheDocument();

    expect(exportButton()).toBeEnabled();
    expect(exportButton()).toHaveAttribute("title", "Export data");
    // #386 puts Import data between Export data and Refresh (spec #386 H1).
    const importSlot = exportButton().nextElementSibling;
    expect(importSlot).toContainElement(screen.getByRole("button", { name: "Import data" }));
    expect(importSlot?.nextElementSibling).toBe(screen.getByRole("button", { name: "Refresh data" }));
    expect(exportSchemaData).not.toHaveBeenCalled();
  });

  it("posts the schema's name when clicked (H2)", async () => {
    executeGraphQL.mockResolvedValue({
      data: { getUsers: { items: [{ name: "Alice" }], totalCount: 1 } },
    });
    exportSchemaData.mockResolvedValue({ isSuccess: false });
    renderTab();
    expect(await screen.findByText("Alice")).toBeInTheDocument();

    await userEvent.click(exportButton());
    expect(exportSchemaData).toHaveBeenCalledWith({
      schemaName: "User",
      messageCoRelationId: expect.any(String),
    });
  });

  it("is disabled while the list is loading (C1)", async () => {
    executeGraphQL.mockReturnValue(new Promise(() => {}));
    renderTab();
    await waitFor(() => expect(executeGraphQL).toHaveBeenCalled());
    expect(exportButton()).toBeDisabled();
  });

  it("is disabled with 0 records, also when a filter matches nothing (C1)", async () => {
    executeGraphQL.mockResolvedValue({ data: { getUsers: { items: [], totalCount: 0 } } });
    renderTab();
    expect(await screen.findByText("No data found")).toBeInTheDocument();
    expect(exportButton()).toBeDisabled();
  });

  it("is disabled when the list shows an error (C1)", async () => {
    executeGraphQL.mockRejectedValue(new Error("boom"));
    renderTab();
    expect(await screen.findByText("Failed to fetch data")).toBeInTheDocument();
    expect(exportButton()).toBeDisabled();
    await userEvent.click(exportButton());
    expect(exportSchemaData).not.toHaveBeenCalled();
  });
});
