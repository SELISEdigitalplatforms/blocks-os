import { fireEvent, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useEffect, useState } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import type { IField, ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";

const getSchemaList = vi.fn();
vi.mock("@/modules/data/data-gateway/services/configuration.service", () => ({
  configurationService: { getSchemaList: (...a: unknown[]) => getSchemaList(...a) },
}));

import SchemaExportPicker, { type SchemaExportScope } from "./schema-export-picker";
import { fetchAllExportSchemas } from "./use-export-schema-list";

const schema = (schemaName: string, fields: IField[] = []): ISchemaDetails =>
  ({ id: `id-${schemaName}`, schemaName, fields }) as unknown as ISchemaDetails;

const ref = (name: string, type: string): IField => ({ name, type, isArray: false });

/** Answers getSchemaList like the server: name-sorted pages of `pageSize` with the total count. */
function serveSchemas(schemas: ISchemaDetails[]) {
  getSchemaList.mockImplementation(async ({ pageNo, pageSize }: { pageNo: number; pageSize: number }) => ({
    isSuccess: true,
    data: { items: schemas.slice((pageNo - 1) * pageSize, pageNo * pageSize), totalCount: schemas.length },
  }));
}

/** The harness state after the last render. */
const latest: { scope: SchemaExportScope; names: Set<string> } = { scope: "all", names: new Set() };

function Harness({ initialScope = "all" as SchemaExportScope, sessionId = 1 }) {
  const [scope, setScope] = useState<SchemaExportScope>(initialScope);
  const [names, setNames] = useState<Set<string>>(() => new Set());
  useEffect(() => {
    latest.scope = scope;
    latest.names = names;
  }, [scope, names]);
  return (
    <SchemaExportPicker
      projectKey="t1"
      sessionId={sessionId}
      scope={scope}
      onScopeChange={setScope}
      selectedNames={names}
      onSelectedNamesChange={setNames}
    />
  );
}

function renderPicker(props: Parameters<typeof Harness>[0] = {}) {
  const Wrapper = createWrapper();
  return render(
    <Wrapper>
      <Harness {...props} />
    </Wrapper>,
  );
}

const chooseSelected = (user: ReturnType<typeof userEvent.setup>) =>
  user.click(screen.getByLabelText("Selected schemas"));

describe("SchemaExportPicker", () => {
  beforeEach(() => {
    getSchemaList.mockReset();
  });

  it("starts on All schemas and makes no list request (H1, C5)", async () => {
    serveSchemas([schema("Order")]);
    renderPicker();
    expect(screen.getByLabelText("All schemas")).toBeChecked();
    expect(screen.queryByPlaceholderText("Search schemas")).not.toBeInTheDocument();
    await new Promise((r) => setTimeout(r, 0));
    expect(getSchemaList).not.toHaveBeenCalled();
  });

  it("shows a searchable checkbox list when Selected is chosen (H4)", async () => {
    const user = userEvent.setup();
    serveSchemas([schema("Customer"), schema("Order")]);
    renderPicker();

    await chooseSelected(user);
    expect(await screen.findByLabelText("Customer")).toBeInTheDocument();
    expect(screen.getByLabelText("Order")).toBeInTheDocument();
    expect(screen.getByPlaceholderText("Search schemas")).toBeInTheDocument();
    expect(getSchemaList).toHaveBeenCalledTimes(1);
    expect(getSchemaList).toHaveBeenCalledWith({
      projectKey: "t1",
      keyword: "",
      pageNo: 1,
      pageSize: 200,
      sortBy: "SchemaName",
      sortDescending: false,
      schemaType: "",
    });
  });

  it("shows a loading row while the list loads", async () => {
    const user = userEvent.setup();
    getSchemaList.mockReturnValue(new Promise(() => {}));
    renderPicker();
    await chooseSelected(user);
    expect(screen.getByText("Loading...")).toBeInTheDocument();
  });

  it("ticks and unticks schemas and shows the count", async () => {
    const user = userEvent.setup();
    serveSchemas([schema("Customer"), schema("Order")]);
    renderPicker();
    await chooseSelected(user);

    await user.click(await screen.findByLabelText("Order"));
    expect(latest.names).toEqual(new Set(["Order"]));
    expect(screen.getByText("1 selected")).toBeInTheDocument();
    await user.click(screen.getByLabelText("Order"));
    expect(latest.names).toEqual(new Set());
    expect(screen.getByText("0 selected")).toBeInTheDocument();
  });

  it("filters in memory without requests and keeps ticks across searches (C4)", async () => {
    const user = userEvent.setup();
    serveSchemas([schema("Customer"), schema("Order")]);
    renderPicker();
    await chooseSelected(user);
    await user.click(await screen.findByLabelText("Customer"));

    const search = screen.getByPlaceholderText("Search schemas");
    await user.type(search, "ORD");
    expect(screen.queryByLabelText("Customer")).not.toBeInTheDocument();
    expect(screen.getByLabelText("Order")).toBeInTheDocument();

    await user.clear(search);
    await user.type(search, "zz");
    expect(screen.getByText("No schemas match")).toBeInTheDocument();

    await user.clear(search);
    expect(screen.getByLabelText("Customer")).toBeChecked();
    expect(getSchemaList).toHaveBeenCalledTimes(1);
  });

  it("says when the project has no schemas (C3)", async () => {
    const user = userEvent.setup();
    serveSchemas([]);
    renderPicker();
    await chooseSelected(user);
    expect(await screen.findByText("No schemas to export")).toBeInTheDocument();
    expect(getSchemaList).toHaveBeenCalledTimes(1);
  });

  it("shows an inline error with Retry that reloads the list (C2)", async () => {
    const user = userEvent.setup();
    getSchemaList.mockRejectedValueOnce(new Error("down"));
    renderPicker();
    await chooseSelected(user);

    expect(await screen.findByText("Couldn't load the schemas.")).toBeInTheDocument();
    serveSchemas([schema("Order")]);
    await user.click(screen.getByRole("button", { name: "Retry" }));
    expect(await screen.findByLabelText("Order")).toBeInTheDocument();
    expect(getSchemaList).toHaveBeenCalledTimes(2);
  });

  it("treats an unsuccessful list answer as an error", async () => {
    const user = userEvent.setup();
    getSchemaList.mockResolvedValue({ isSuccess: false, data: null });
    renderPicker();
    await chooseSelected(user);
    expect(await screen.findByText("Couldn't load the schemas.")).toBeInTheDocument();
  });

  it("warns about unselected referenced schemas and adds them transitively (H6, H7)", async () => {
    const user = userEvent.setup();
    serveSchemas([
      schema("Address"),
      schema("Customer", [ref("address", "Address")]),
      schema("Order", [ref("customer", "Customer")]),
    ]);
    renderPicker();
    await chooseSelected(user);
    await user.click(await screen.findByLabelText("Order"));

    const status = screen.getByRole("status");
    expect(status).toHaveTextContent("Order references Customer");
    await user.click(screen.getByRole("button", { name: "Add referenced schemas" }));

    expect(latest.names).toEqual(new Set(["Order", "Customer", "Address"]));
    expect(screen.getByLabelText("Customer")).toBeChecked();
    expect(screen.getByLabelText("Address")).toBeChecked();
    expect(screen.queryByText(/references/)).not.toBeInTheDocument();
    expect(getSchemaList).toHaveBeenCalledTimes(1);
  });

  it("shows at most five warning lines, then how many more", async () => {
    const user = userEvent.setup();
    const targets = ["A1", "A2", "A3", "A4", "A5", "A6", "A7"].map((n) => schema(n));
    serveSchemas([...targets, schema("Hub", targets.map((t) => ref(t.schemaName.toLowerCase(), t.schemaName)))]);
    renderPicker();
    await chooseSelected(user);
    await user.click(await screen.findByLabelText("Hub"));

    expect(screen.getAllByText(/^Hub references A\d$/)).toHaveLength(5);
    expect(screen.getByText("and 2 more")).toBeInTheDocument();
  });

  it("loads every page of a 450-schema project and sees schema #430 in search and the warning (C12)", async () => {
    const user = userEvent.setup();
    const names = Array.from({ length: 450 }, (_, i) => `S${String(i + 1).padStart(3, "0")}`);
    const schemas = names.map((n) => (n === "S001" ? schema(n, [ref("target", "S430")]) : schema(n)));
    serveSchemas(schemas);
    renderPicker();
    await chooseSelected(user);

    // The list renders only once all three pages are in. Plain DOM queries keep this 450-row test fast.
    expect(await screen.findByText("S450")).toBeInTheDocument();
    expect(getSchemaList).toHaveBeenCalledTimes(3);
    expect(getSchemaList.mock.calls.map(([p]) => (p as { pageNo: number }).pageNo)).toEqual([1, 2, 3]);
    expect(document.querySelectorAll('button[role="checkbox"]')).toHaveLength(450);

    const search = screen.getByPlaceholderText("Search schemas");
    fireEvent.change(search, { target: { value: "s430" } });
    expect(document.querySelectorAll('button[role="checkbox"]')).toHaveLength(1);
    expect(document.getElementById("export-schema-item-id-S430")).toBeInTheDocument();

    fireEvent.change(search, { target: { value: "S001" } });
    fireEvent.click(document.getElementById("export-schema-item-id-S001") as HTMLElement);
    expect(screen.getByRole("status")).toHaveTextContent("S001 references S430");
    expect(getSchemaList).toHaveBeenCalledTimes(3);
  }, 30_000);

  it("keeps the list when switching back to All and to Selected again (C7 state, one load per session)", async () => {
    const user = userEvent.setup();
    serveSchemas([schema("Order")]);
    renderPicker();
    await chooseSelected(user);
    await user.click(await screen.findByLabelText("Order"));

    await user.click(screen.getByLabelText("All schemas"));
    expect(latest.scope).toBe("all");
    expect(screen.queryByLabelText("Order")).not.toBeInTheDocument();

    await chooseSelected(user);
    expect(screen.getByLabelText("Order")).toBeChecked();
    expect(getSchemaList).toHaveBeenCalledTimes(1);
  });
});

describe("fetchAllExportSchemas", () => {
  beforeEach(() => {
    getSchemaList.mockReset();
  });

  it("makes one request for 200 schemas or fewer", async () => {
    serveSchemas(Array.from({ length: 200 }, (_, i) => schema(`S${i}`)));
    await expect(fetchAllExportSchemas("t1")).resolves.toHaveLength(200);
    expect(getSchemaList).toHaveBeenCalledTimes(1);
  });

  it("stops when a page comes back short even if the total said more", async () => {
    getSchemaList.mockResolvedValueOnce({
      isSuccess: true,
      data: { items: [schema("A")], totalCount: 500 },
    });
    await expect(fetchAllExportSchemas("t1")).resolves.toHaveLength(1);
    expect(getSchemaList).toHaveBeenCalledTimes(1);
  });

  it("drops a duplicate that shifted onto the next page", async () => {
    const page1 = Array.from({ length: 200 }, (_, i) => schema(`S${i}`));
    getSchemaList
      .mockResolvedValueOnce({ isSuccess: true, data: { items: page1, totalCount: 201 } })
      .mockResolvedValueOnce({ isSuccess: true, data: { items: [page1[199]], totalCount: 201 } });
    const all = await fetchAllExportSchemas("t1");
    expect(all).toHaveLength(200);
    expect(getSchemaList).toHaveBeenCalledTimes(2);
  });

  it("keeps paging when a full page carried a duplicate, so no schema is dropped", async () => {
    const all = Array.from({ length: 400 }, (_, i) => schema(`S${String(i).padStart(3, "0")}`));
    getSchemaList
      .mockResolvedValueOnce({ isSuccess: true, data: { items: all.slice(0, 200), totalCount: 400 } })
      // A schema created before S000 shifts S199 onto page 2, which is still full.
      .mockResolvedValueOnce({ isSuccess: true, data: { items: all.slice(199, 399), totalCount: 400 } })
      .mockResolvedValueOnce({ isSuccess: true, data: { items: all.slice(399), totalCount: 400 } });
    await expect(fetchAllExportSchemas("t1")).resolves.toHaveLength(400);
    expect(getSchemaList).toHaveBeenCalledTimes(3);
  });

  it("fails when the answer has no total count", async () => {
    getSchemaList.mockResolvedValueOnce({ isSuccess: true, data: { items: [schema("A")] } });
    await expect(fetchAllExportSchemas("t1")).rejects.toThrow();
  });
});
