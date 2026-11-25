import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactElement } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import type { PublishedRecordShape } from "@/modules/data/data-gateway/utils/published-record-shape";

vi.mock("@/lib/runtime-env", () => ({
  getRuntimeEnv: (key: string) => (key === "BLOCKS_X_BLOCKS_KEY" ? "key-123" : ""),
}));

const getMockData = vi.hoisted(() => vi.fn());
vi.mock("@/modules/data/data-gateway/services/configuration.service", () => ({
  configurationService: { getMockData },
}));

const toasts = vi.hoisted(() => ({ showSuccessToast: vi.fn(), showErrorToast: vi.fn() }));
vi.mock("@/hooks/use-toast", () => toasts);

vi.mock("@/modules/data/data-gateway/components/playground/monaco-editor", () => {
  function MockEditor({
    path,
    value,
    onChange,
    options,
  }: {
    path?: string;
    value?: string;
    onChange?: (value: string | undefined) => void;
    options?: { readOnly?: boolean };
  }) {
    return (
      <textarea
        aria-label="JSON editor"
        data-path={path}
        value={value}
        readOnly={options?.readOnly}
        onChange={(event) => onChange?.(event.target.value)}
      />
    );
  }
  return { PlaygroundMonacoEditor: MockEditor, usePlaygroundMonacoTheme: () => "light" };
});

import RecordEditDrawer, {
  type RecordEditDrawerProps,
} from "@/modules/data/data-gateway/components/schema-data/record-edit-drawer";

// ---------------------------------------------------------------------------
// Fixtures
// ---------------------------------------------------------------------------

const f = (name: string, type: string, extra: Partial<ShapeField> = {}): ShapeField => ({
  name,
  type,
  isArray: false,
  isBase: false,
  ...extra,
});

type OkShape = Extract<PublishedRecordShape, { status: "ok" }>;

const SHAPE: OkShape = {
  status: "ok",
  itemTypeName: "Order",
  editable: [
    f("Title", "String"),
    f("Count", "Int"),
    f("Price", "Float"),
    f("Active", "Boolean"),
    f("DueDate", "DateTime"),
    f("Status", "Enum", { enumValues: ["Open", "Closed"] }),
    f("Address", "AddressInput", { children: [f("Street", "String"), f("Zip", "String")] }),
    f("Labels", "String", { isArray: true }),
    f("Location", "GeoJson"),
    f("Secret", "String"),
  ],
  readOnly: ["ItemId", "CreatedDate", "CreatedBy", "LastUpdatedBy", "Meta"],
  selectable: [
    "ItemId",
    "CreatedDate",
    "CreatedBy",
    "LastUpdatedBy",
    "Meta",
    "Title",
    "Count",
    "Price",
    "Active",
    "DueDate",
    "Status",
    "Address",
    "Labels",
    "Location",
    "Secret",
  ],
  dateTimeFields: ["CreatedDate", "DueDate"],
};

const PII: ReadonlySet<string> = new Set(["Secret"]);
const SECRET_VALUE = "TOPSECRET-4711";

/** The record as text, so number tokens stay as written. The server wrongly includes the PII field. */
const RECORD_TEXT =
  '{"ItemId":"a1","CreatedDate":"2026-01-02T03:04:05Z","CreatedBy":null,"Meta":{"v":1},' +
  '"Title":"Old","Count":9007199254740993,"Price":1.5,"Active":true,"DueDate":"2026-03-04T05:06:07Z",' +
  '"Status":"Open","Address":{"Street":"Main","Zip":"1"},"Labels":["a"],' +
  '"Location":{"type":"Point","coordinates":[1,2]},"Secret":"' +
  SECRET_VALUE +
  '"}';

const BASE = `${window.location.origin}/api/data/gateway`;

// ---------------------------------------------------------------------------
// fetch stub
// ---------------------------------------------------------------------------

type Call = {
  url: string;
  method: string;
  body?: string;
  signal?: AbortSignal;
  headers: Record<string, string>;
};
type Reply = Response | Error | Promise<Response>;

const calls: Call[] = [];
const queues: Record<string, Reply[]> = { GET: [], PATCH: [] };

const fetchMock = vi.fn((url: string, init: RequestInit) => {
  const method = init.method ?? "GET";
  calls.push({
    url,
    method,
    body: init.body as string | undefined,
    signal: init.signal ?? undefined,
    headers: init.headers as Record<string, string>,
  });
  const next = queues[method]?.shift();
  if (!next) return Promise.reject(new Error(`no reply queued for ${method}`));
  if (next instanceof Error) return Promise.reject(next);
  return Promise.resolve(next);
});

const ok = (body: string) =>
  new Response(body, { status: 200, headers: { "Content-Type": "application/json" } });
const problem = (status: number, body: Record<string, unknown>) =>
  new Response(JSON.stringify({ status, title: "Problem", ...body }), {
    status,
    headers: { "Content-Type": "application/problem+json" },
  });

const queue = (method: "GET" | "PATCH", ...replies: Reply[]) => queues[method].push(...replies);
const gets = () => calls.filter((c) => c.method === "GET");
const patches = () => calls.filter((c) => c.method === "PATCH");

/** A reply the test resolves when it wants. */
function deferred() {
  let resolve!: (response: Response) => void;
  const promise = new Promise<Response>((r) => {
    resolve = r;
  });
  return { promise, resolve };
}

// ---------------------------------------------------------------------------
// Rendering helpers
// ---------------------------------------------------------------------------

type Handlers = {
  onClose: ReturnType<typeof vi.fn>;
  onRefetch: ReturnType<typeof vi.fn>;
  onCloseAutoFocus: ReturnType<typeof vi.fn>;
};

/** Test props: the target is given by its id, and the shape it opens with can be overridden. */
type DrawerTestProps = Partial<Omit<RecordEditDrawerProps, "target">> & {
  target?: { itemId: string } | null;
  shape?: OkShape;
};

function drawer(
  { target = { itemId: "a1" }, shape = SHAPE, ...props }: DrawerTestProps,
  handlers: Handlers,
): ReactElement {
  return (
    <TooltipProvider>
      <RecordEditDrawer
        target={target && { entity: "Order", itemId: target.itemId, shape }}
        pii={PII}
        hasUnpublishedChanges={false}
        onClose={handlers.onClose}
        onRefetch={handlers.onRefetch}
        onCloseAutoFocus={handlers.onCloseAutoFocus}
        {...props}
      />
    </TooltipProvider>
  );
}

function setup(props: DrawerTestProps = {}) {
  const handlers: Handlers = { onClose: vi.fn(), onRefetch: vi.fn(), onCloseAutoFocus: vi.fn() };
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  const view = render(drawer(props, handlers));
  const rerender = (next: DrawerTestProps) =>
    view.rerender(drawer({ ...props, ...next }, handlers));
  return { ...handlers, user, view, rerender };
}

/** Renders the drawer with the record loaded. */
async function setupLoaded(props: DrawerTestProps = {}, recordText = RECORD_TEXT) {
  queue("GET", ok(recordText));
  const result = setup(props);
  await screen.findByLabelText(/^Title/);
  return result;
}

const input = (name: string) =>
  screen.getByLabelText((label) => label.startsWith(name)) as HTMLInputElement;
const jsonEditor = (name: string) =>
  within(screen.getByRole("group", { name: (label) => label.startsWith(name) })).getByRole(
    "textbox",
  ) as HTMLTextAreaElement;
const saveButton = () => screen.getByRole("button", { name: "Save" });
const footerCancel = () =>
  within(screen.getByRole("dialog", { name: "Edit record" })).getByRole("button", {
    name: "Cancel",
  });
const type = (element: HTMLElement, value: string) =>
  fireEvent.change(element, { target: { value } });

beforeEach(() => {
  calls.length = 0;
  queues.GET = [];
  queues.PATCH = [];
  fetchMock.mockClear();
  getMockData.mockReset();
  getMockData.mockResolvedValue(undefined);
  toasts.showSuccessToast.mockReset();
  toasts.showErrorToast.mockReset();
  vi.stubGlobal("fetch", fetchMock);
});

afterEach(() => {
  vi.unstubAllGlobals();
});

// ---------------------------------------------------------------------------
// Load
// ---------------------------------------------------------------------------

describe("RecordEditDrawer: loading", () => {
  it("H3: shows the skeleton with Save disabled until the GET answers", async () => {
    const pending = deferred();
    queue("GET", pending.promise);
    setup();
    expect(screen.getByRole("dialog", { name: "Edit record" })).toBeInTheDocument();
    expect(screen.queryByLabelText(/^Title/)).not.toBeInTheDocument();
    expect(document.querySelector('[aria-hidden="true"].space-y-4')).not.toBeNull();
    expect(saveButton()).toBeDisabled();
    expect(screen.getAllByText("a1").length).toBeGreaterThan(0);

    pending.resolve(ok(RECORD_TEXT));
    await screen.findByLabelText(/^Title/);
  });

  it("H3, C10: sends exactly one GET whose select is the published names minus PII", async () => {
    await setupLoaded();
    expect(calls).toHaveLength(1);
    const [get] = gets();
    const url = new URL(get.url);
    expect(`${url.origin}${url.pathname}`).toBe(`${BASE}/Order/a1`);
    expect(url.searchParams.get("select")).toBe(
      "ItemId,CreatedDate,CreatedBy,LastUpdatedBy,Meta,Title,Count,Price,Active,DueDate,Status,Address,Labels,Location",
    );
    expect(url.searchParams.get("select")).not.toContain("Secret");
    expect(get.headers["x-blocks-key"]).toBe("key-123");
  });

  it("H4: prefills each input per its published type, numbers and JSON as written", async () => {
    await setupLoaded();
    expect(input("Title")).toHaveValue("Old");
    expect(input("Count")).toHaveValue("9007199254740993");
    expect(input("Count")).toHaveAttribute("inputMode", "numeric");
    expect(input("Price")).toHaveValue("1.5");
    expect(input("Price")).toHaveAttribute("inputMode", "decimal");
    expect(screen.getByRole("switch")).toBeChecked();
    expect(input("DueDate")).toHaveAttribute("type", "datetime-local");
    // jsdom serialises a datetime-local value with milliseconds; the instant is what matters.
    expect(input("DueDate").value.slice(0, 19)).toBe("2026-03-04T05:06:07");
    expect(screen.getByRole("combobox")).toHaveTextContent("Open");
    expect(JSON.parse(jsonEditor("Address").value)).toEqual({ Street: "Main", Zip: "1" });
    expect(JSON.parse(jsonEditor("Labels").value)).toEqual(["a"]);
    expect(JSON.parse(jsonEditor("Location").value)).toEqual({
      type: "Point",
      coordinates: [1, 2],
    });
  });

  it("C10: a PII input is an empty password input and the seeded PII value is nowhere in the DOM", async () => {
    const { user } = await setupLoaded();
    const secret = input("Secret");
    expect(secret).toHaveAttribute("type", "password");
    expect(secret).toHaveValue("");
    expect(secret).toHaveAttribute("placeholder", "Hidden. Type a new value to replace it.");
    await user.click(screen.getByRole("button", { name: "System fields" }));
    expect(document.body.innerHTML).not.toContain(SECRET_VALUE);
  });

  it("H5: System fields start collapsed, then list the read-only values present with dates formatted", async () => {
    const { user } = await setupLoaded();
    const trigger = screen.getByRole("button", { name: "System fields" });
    expect(trigger).toHaveAttribute("aria-expanded", "false");
    expect(screen.queryByText("2 Jan 2026, 03:04")).not.toBeInTheDocument();

    await user.click(trigger);
    expect(trigger).toHaveAttribute("aria-expanded", "true");
    const list = document.querySelector("dl")!;
    const rows = [...list.querySelectorAll("dt")].map((dt) => [
      dt.textContent,
      dt.nextElementSibling?.textContent,
    ]);
    expect(rows).toEqual([
      ["ItemId", "a1"],
      ["CreatedDate", "2 Jan 2026, 03:04"],
      ["CreatedBy", "—"],
      ["Meta", '{"v":1}'],
    ]);
  });

  it("shows no System fields section when none of the read-only fields is present", async () => {
    await setupLoaded({}, '{"Title":"Old"}');
    expect(screen.queryByRole("button", { name: "System fields" })).not.toBeInTheDocument();
  });

  it("H17: shows the unpublished-changes note only when the schema has unpublished changes", async () => {
    const { rerender } = await setupLoaded({ hasUnpublishedChanges: true });
    const note =
      "Fields come from the published schema. Unpublished changes appear here after publishing.";
    expect(screen.getByText(note)).toBeInTheDocument();
    rerender({ hasUnpublishedChanges: false });
    expect(screen.queryByText(note)).not.toBeInTheDocument();
  });

  it("a schema with no editable fields says so and keeps Save disabled", async () => {
    queue("GET", ok(RECORD_TEXT));
    setup({ shape: { ...SHAPE, editable: [] } });
    expect(await screen.findByText("This schema has no editable fields.")).toBeInTheDocument();
    expect(saveButton()).toBeDisabled();
  });
});

describe("RecordEditDrawer: load failures (§6.5)", () => {
  it("C3: a 404 on GET shows the detail, closes and refetches once", async () => {
    queue("GET", problem(404, { detail: "No record with this id was found." }));
    const { onClose, onRefetch } = setup();
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(onRefetch).toHaveBeenCalledTimes(1);
    expect(toasts.showErrorToast).toHaveBeenCalledWith({
      title: "Couldn't load the record",
      errors: ["No record with this id was found."],
    });
  });

  it("C6: no response on GET shows an inline error, and Retry sends one new GET", async () => {
    queue("GET", new TypeError("Failed to fetch"), ok(RECORD_TEXT));
    const { user, onClose, onRefetch } = setup();
    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Couldn't load the record");
    expect(alert).toHaveTextContent("The request didn't complete.");
    expect(gets()).toHaveLength(1);

    await user.click(within(alert).getByRole("button", { name: "Retry" }));
    await screen.findByLabelText(/^Title/);
    expect(gets()).toHaveLength(2);
    expect(onClose).not.toHaveBeenCalled();
    expect(onRefetch).not.toHaveBeenCalled();
    expect(toasts.showErrorToast).not.toHaveBeenCalled();
  });

  it("a non-404 GET failure shows the gateway detail inline with Retry", async () => {
    queue("GET", problem(403, { detail: "Not allowed to read." }));
    const { onClose, onRefetch } = setup();
    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Not allowed to read.");
    expect(within(alert).getByRole("button", { name: "Retry" })).toBeInTheDocument();
    expect(saveButton()).toBeDisabled();
    expect(onClose).not.toHaveBeenCalled();
    expect(onRefetch).not.toHaveBeenCalled();
  });

  it("a 200 GET that is not a JSON object is shown inline as an unexpected answer", async () => {
    queue("GET", ok("[]"));
    setup();
    expect(await screen.findByRole("alert")).toHaveTextContent("The gateway answered 200.");
  });

  it("an unsafe id sends no request, shows the id toast and closes without a refetch", async () => {
    const { onClose, onRefetch } = setup({ target: { itemId: ".." } });
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(calls).toHaveLength(0);
    expect(onRefetch).not.toHaveBeenCalled();
    expect(toasts.showErrorToast).toHaveBeenCalledWith({
      title: "Couldn't load the record",
      errors: ["This record's id can't be used in a request."],
    });
  });
});

// ---------------------------------------------------------------------------
// Save
// ---------------------------------------------------------------------------

describe("RecordEditDrawer: saving", () => {
  it("C1: keeps Save disabled while nothing differs from the loaded record", async () => {
    const { user } = await setupLoaded();
    expect(saveButton()).toBeDisabled();
    type(input("Title"), "Changed");
    expect(saveButton()).toBeEnabled();
    type(input("Title"), "Old");
    expect(saveButton()).toBeDisabled();
    await user.click(saveButton());
    expect(patches()).toHaveLength(0);
  });

  it("H6, H7: sends one PATCH with exactly the changed fields, toasts, closes and refetches once", async () => {
    const { user, onClose, onRefetch } = await setupLoaded();
    queue("PATCH", ok('{"acknowledged":true,"itemId":"a1"}'));
    type(input("Title"), "New");
    type(input("Count"), "42");
    await user.click(screen.getByRole("switch"));
    await user.click(saveButton());

    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(patches()).toHaveLength(1);
    const [patch] = patches();
    expect(patch.url).toBe(`${BASE}/Order/a1`);
    expect(patch.headers["Content-Type"]).toBe("application/json");
    expect(patch.body).toBe('{"Title":"New","Count":42,"Active":false}');
    expect(toasts.showSuccessToast).toHaveBeenCalledWith({ description: "Record saved" });
    expect(onRefetch).toHaveBeenCalledTimes(1);
  });

  it("H8: a value typed into a PII input is sent", async () => {
    const { user, onClose } = await setupLoaded();
    queue("PATCH", ok("{}"));
    type(input("Secret"), "replacement");
    await user.click(saveButton());
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(patches()[0].body).toBe('{"Secret":"replacement"}');
  });

  it("H13: a JSON field is sent verbatim, big number tokens not rounded", async () => {
    const { user, onClose } = await setupLoaded();
    queue("PATCH", ok("{}"));
    type(jsonEditor("Location"), '{"type":"Point","coordinates":[9007199254740993,2]}');
    await user.click(saveButton());
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(patches()[0].body).toBe(
      '{"Location":{"type":"Point","coordinates":[9007199254740993,2]}}',
    );
  });

  it("H14: a String field cleared to empty sends an empty string", async () => {
    const { user, onClose } = await setupLoaded();
    queue("PATCH", ok("{}"));
    type(input("Title"), "");
    expect(screen.queryByText("This field can't be cleared.")).not.toBeInTheDocument();
    await user.click(saveButton());
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(patches()[0].body).toBe('{"Title":""}');
  });

  it("H15: an Enum offers exactly the published values, no empty option, and sends the member name", async () => {
    const { user, onClose } = await setupLoaded();
    queue("PATCH", ok("{}"));
    await user.click(screen.getByRole("combobox"));
    const options = await screen.findAllByRole("option");
    expect(options.map((option) => option.textContent)).toEqual(["Open", "Closed"]);
    await user.click(screen.getByRole("option", { name: "Closed" }));
    expect(screen.getByRole("combobox")).toHaveTextContent("Closed");
    await user.click(saveButton());
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(patches()[0].body).toBe('{"Status":"Closed"}');
  });

  it("H16: a DateTime is labelled UTC and sent with Z", async () => {
    const { user, onClose } = await setupLoaded();
    queue("PATCH", ok("{}"));
    expect(document.getElementById(`${input("DueDate").id}-label`)).toHaveTextContent("UTC");
    type(input("DueDate"), "2026-05-06T07:08");
    await user.click(saveButton());
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(patches()[0].body).toBe('{"DueDate":"2026-05-06T07:08:00Z"}');
  });

  it("C13: a pending PATCH disables Save and Cancel, makes inputs read-only, and a second click sends nothing", async () => {
    const { user, onClose } = await setupLoaded();
    const pending = deferred();
    queue("PATCH", pending.promise);
    type(input("Title"), "New");
    await user.click(saveButton());

    await waitFor(() => expect(saveButton()).toBeDisabled());
    expect(saveButton()).toHaveAttribute("aria-busy", "true");
    expect(footerCancel()).toBeDisabled();
    expect(screen.getByRole("button", { name: "Close" })).toBeDisabled();
    expect(input("Title")).toHaveAttribute("readonly");
    await user.click(saveButton());
    fireEvent.click(saveButton());
    expect(patches()).toHaveLength(1);

    await act(async () => pending.resolve(ok("{}")));
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(patches()).toHaveLength(1);
  });
});

describe("RecordEditDrawer: client checks (C11, C12)", () => {
  const blocked = async (message: string, user: ReturnType<typeof userEvent.setup>) => {
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(saveButton()).toBeDisabled();
    await user.click(saveButton());
    expect(patches()).toHaveLength(0);
  };

  it("C12: an invalid whole number blocks Save", async () => {
    const { user } = await setupLoaded();
    type(input("Count"), "4.5");
    expect(input("Count")).toHaveAttribute("aria-invalid", "true");
    await blocked("Enter a whole number.", user);
  });

  it("C12: an invalid Float blocks Save", async () => {
    const { user } = await setupLoaded();
    type(input("Price"), "1.2.3");
    await blocked("Enter a number.", user);
  });

  it("C12: an emptied number blocks Save", async () => {
    const { user } = await setupLoaded();
    type(input("Count"), "");
    await blocked("This field can't be cleared.", user);
  });

  it("C12: an emptied DateTime blocks Save", async () => {
    const { user } = await setupLoaded();
    type(input("DueDate"), "");
    await blocked("This field can't be cleared.", user);
  });

  it("C11: invalid JSON blocks Save", async () => {
    const { user } = await setupLoaded();
    type(jsonEditor("Address"), '{"Street":');
    expect(screen.getByRole("group", { name: /^Address/ })).toHaveAttribute("aria-invalid", "true");
    await blocked("Enter valid JSON.", user);
  });

  it("C11: the null literal blocks Save", async () => {
    const { user } = await setupLoaded();
    type(jsonEditor("Address"), "null");
    await blocked("This field can't be set to null.", user);
  });

  it("C11: a key outside the published DTO children blocks Save", async () => {
    const { user } = await setupLoaded();
    type(jsonEditor("Address"), '{"Street":"x","Zip2":"1"}');
    await blocked("Zip2 isn't a field of this type.", user);
  });
});

describe("RecordEditDrawer: save failures (§6.5)", () => {
  it.each([400, 409])(
    "C2: %i with errors puts mapped messages under fields, toasts the rest with detail, focuses the first",
    async (status) => {
      const { user, onClose, onRefetch } = await setupLoaded();
      queue(
        "PATCH",
        problem(status, {
          detail: "Validation failed.",
          errors: [
            { field: "Count", message: "Count is too big." },
            { field: "Title", message: "Title must be unique." },
            { field: "Other", message: "Other is not writable." },
          ],
        }),
      );
      type(input("Title"), "Dup");
      type(input("Count"), "5");
      await user.click(saveButton());

      expect(await screen.findByText("Title must be unique.")).toBeInTheDocument();
      const title = input("Title");
      expect(title).toHaveAttribute("aria-invalid", "true");
      expect(document.getElementById(title.getAttribute("aria-describedby")!)).toHaveTextContent(
        "Title must be unique.",
      );
      expect(input("Count")).toHaveAttribute("aria-invalid", "true");
      expect(input("Count")).toHaveAccessibleDescription("Count is too big.");
      await waitFor(() => expect(title).toHaveFocus());
      expect(toasts.showErrorToast).toHaveBeenCalledWith({
        title: "Couldn't save the record",
        errors: ["Other is not writable.", "Validation failed."],
      });
      expect(onClose).not.toHaveBeenCalled();
      expect(onRefetch).not.toHaveBeenCalled();
      expect(title).toHaveValue("Dup");

      // Editing the field clears the gateway's message for it.
      type(title, "Unique");
      expect(screen.queryByText("Title must be unique.")).not.toBeInTheDocument();
      expect(screen.getByText("Count is too big.")).toBeInTheDocument();
    },
  );

  it("C3: a 404 on PATCH toasts the detail, closes and refetches once", async () => {
    const { user, onClose, onRefetch } = await setupLoaded();
    queue("PATCH", problem(404, { detail: "No record with this id was found." }));
    type(input("Title"), "New");
    await user.click(saveButton());
    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(onRefetch).toHaveBeenCalledTimes(1);
    expect(toasts.showErrorToast).toHaveBeenCalledWith({
      title: "Couldn't save the record",
      errors: ["No record with this id was found."],
    });
  });

  it("C4: a 401 after the transport's single retry toasts the detail and keeps the drawer and values", async () => {
    const { user, onClose, onRefetch } = await setupLoaded();
    queue(
      "PATCH",
      problem(401, { detail: "Session ended." }),
      problem(401, { detail: "Session ended." }),
    );
    type(input("Title"), "New");
    await user.click(saveButton());
    await waitFor(() =>
      expect(toasts.showErrorToast).toHaveBeenCalledWith({
        title: "Couldn't save the record",
        errors: ["Session ended."],
      }),
    );
    expect(getMockData).toHaveBeenCalledTimes(1);
    expect(patches()).toHaveLength(2);
    expect(onClose).not.toHaveBeenCalled();
    expect(onRefetch).not.toHaveBeenCalled();
    expect(input("Title")).toHaveValue("New");
    expect(saveButton()).toBeEnabled();
  });

  it.each([
    [400, { detail: "Body is not valid JSON." }, ["Body is not valid JSON."]],
    [403, { detail: "Not allowed." }, ["Not allowed."]],
    [413, { detail: "Too large." }, ["Too large."]],
    [415, { detail: "Wrong media type." }, ["Wrong media type."]],
    [
      500,
      { detail: "Server failed.", traceId: "trace-9" },
      ["Server failed.", "Trace ID: trace-9"],
    ],
    [418, { detail: "Teapot." }, ["The gateway answered 418."]],
  ] as const)(
    "C5: %i toasts its message and keeps the drawer open with no refetch",
    async (status, body, lines) => {
      const { user, onClose, onRefetch } = await setupLoaded();
      queue("PATCH", problem(status, body));
      type(input("Title"), "New");
      await user.click(saveButton());
      await waitFor(() =>
        expect(toasts.showErrorToast).toHaveBeenCalledWith({
          title: "Couldn't save the record",
          errors: [...lines],
        }),
      );
      expect(onClose).not.toHaveBeenCalled();
      expect(onRefetch).not.toHaveBeenCalled();
      expect(input("Title")).toHaveValue("New");
      expect(screen.getByRole("dialog", { name: "Edit record" })).toBeInTheDocument();
    },
  );

  it("C6: no response on PATCH shows the uncertain toast, refetches once and stays open", async () => {
    const { user, onClose, onRefetch } = await setupLoaded();
    queue("PATCH", new TypeError("Failed to fetch"));
    type(input("Title"), "New");
    await user.click(saveButton());
    await waitFor(() => expect(onRefetch).toHaveBeenCalledTimes(1));
    expect(toasts.showErrorToast).toHaveBeenCalledWith({
      title: "Couldn't save the record",
      errors: [
        "The request didn't complete. The list was refreshed; check whether the change was saved.",
      ],
    });
    expect(onClose).not.toHaveBeenCalled();
    expect(input("Title")).toHaveValue("New");
  });

  it("a PATCH answer after unmount still toasts and refetches without setting state", async () => {
    const { user, view, onRefetch } = await setupLoaded();
    const pending = deferred();
    queue("PATCH", pending.promise);
    type(input("Title"), "New");
    await user.click(saveButton());
    view.unmount();
    await act(async () =>
      pending.resolve(
        problem(400, { detail: "Bad.", errors: [{ field: "Title", message: "Bad title." }] }),
      ),
    );
    await waitFor(() => expect(toasts.showErrorToast).toHaveBeenCalled());
    expect(onRefetch).not.toHaveBeenCalled();
  });
});

// ---------------------------------------------------------------------------
// Closing
// ---------------------------------------------------------------------------

describe("RecordEditDrawer: closing", () => {
  it("closes without asking when nothing changed", async () => {
    const { user, onClose } = await setupLoaded();
    await user.click(footerCancel());
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(screen.queryByText("Discard changes?")).not.toBeInTheDocument();
  });

  it("C21: closing with changes asks to discard; Cancel keeps the values", async () => {
    const { user, onClose } = await setupLoaded();
    type(input("Title"), "Unsaved");
    await user.click(footerCancel());
    const dialog = await screen.findByRole("dialog", { name: "Discard changes?" });
    expect(dialog).toHaveTextContent("Your changes to this record haven't been saved.");
    await user.click(within(dialog).getByRole("button", { name: "Cancel" }));
    await waitFor(() =>
      expect(screen.queryByRole("dialog", { name: "Discard changes?" })).not.toBeInTheDocument(),
    );
    expect(onClose).not.toHaveBeenCalled();
    expect(input("Title")).toHaveValue("Unsaved");
  });

  it("C21: Esc on the discard dialog keeps editing", async () => {
    const { user, onClose } = await setupLoaded();
    type(input("Title"), "Unsaved");
    await user.click(footerCancel());
    await screen.findByRole("dialog", { name: "Discard changes?" });
    await user.keyboard("{Escape}");
    await waitFor(() =>
      expect(screen.queryByRole("dialog", { name: "Discard changes?" })).not.toBeInTheDocument(),
    );
    expect(onClose).not.toHaveBeenCalled();
    expect(input("Title")).toHaveValue("Unsaved");
  });

  it("C21: Discard closes the drawer with no request", async () => {
    const { user, onClose } = await setupLoaded();
    type(input("Title"), "Unsaved");
    await user.click(screen.getByRole("button", { name: "Close" }));
    const dialog = await screen.findByRole("dialog", { name: "Discard changes?" });
    await user.click(within(dialog).getByRole("button", { name: "Discard" }));
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(calls).toHaveLength(1);
    expect(patches()).toHaveLength(0);
  });

  it("C22: a GET answer arriving after the drawer closed is ignored, and that GET was aborted", async () => {
    const first = deferred();
    queue("GET", first.promise);
    const { rerender, onClose, onRefetch } = setup();
    await waitFor(() => expect(gets()).toHaveLength(1));
    rerender({ target: null });
    expect(gets()[0].signal?.aborted).toBe(true);
    await act(async () => first.resolve(problem(404, { detail: "gone" })));
    expect(onClose).not.toHaveBeenCalled();
    expect(onRefetch).not.toHaveBeenCalled();
    expect(toasts.showErrorToast).not.toHaveBeenCalled();
  });

  it("C22: a GET answer for the previous record is ignored after switching to a new record", async () => {
    const first = deferred();
    const second = deferred();
    queue("GET", first.promise, second.promise);
    const { rerender } = setup();
    await waitFor(() => expect(gets()).toHaveLength(1));
    rerender({ target: { itemId: "b2" } });
    await waitFor(() => expect(gets()).toHaveLength(2));
    expect(gets()[0].signal?.aborted).toBe(true);
    expect(gets()[1].url).toContain("/Order/b2?");

    await act(async () => second.resolve(ok('{"ItemId":"b2","Title":"Fresh"}')));
    await screen.findByLabelText(/^Title/);
    await act(async () => first.resolve(ok('{"ItemId":"a1","Title":"Stale"}')));
    expect(input("Title")).toHaveValue("Fresh");
  });

  it("C18: passes onCloseAutoFocus to the drawer content, which calls it when the drawer closes", async () => {
    const { rerender, onCloseAutoFocus } = await setupLoaded();
    expect(onCloseAutoFocus).not.toHaveBeenCalled();
    rerender({ target: null });
    await waitFor(() => expect(onCloseAutoFocus).toHaveBeenCalledTimes(1));
    expect(screen.queryByRole("dialog", { name: "Edit record" })).not.toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------
// Rework R3 (#55 comment 7160177372): a non-array DTO field with an array child, from the `Service` schema
// (UserIds: Users { Id: String[] }), resolved through the published introspection as the tab does.
// ---------------------------------------------------------------------------

describe("RecordEditDrawer: DTO object field with an array child (Service.UserIds)", () => {
  const named = (kind: string, name: string) => ({ kind, name, ofType: null });
  const list = (ofType: unknown) => ({ kind: "LIST", name: null, ofType });
  const SERVICE_INTROSPECTION = {
    data: {
      __schema: {
        queryType: { name: "Query" },
        types: [
          {
            kind: "OBJECT",
            name: "Query",
            fields: [{ name: "getServices", args: [], type: named("OBJECT", "ServiceList") }],
          },
          {
            kind: "OBJECT",
            name: "ServiceList",
            fields: [
              { name: "items", args: [], type: list(named("OBJECT", "Service")) },
              { name: "totalCount", args: [], type: named("SCALAR", "Int") },
            ],
          },
          {
            kind: "OBJECT",
            name: "Service",
            fields: ["ItemId", "Name", "IsActive", "Owner", "UserIds", "Tags", "Create"].map(
              (name) => ({
                name,
                args: [],
                type: named("SCALAR", "String"),
              }),
            ),
          },
          {
            kind: "INPUT_OBJECT",
            name: "ServiceUpdateInput",
            inputFields: [
              { name: "Name", type: named("SCALAR", "String") },
              { name: "IsActive", type: named("SCALAR", "Boolean") },
              { name: "Owner", type: named("SCALAR", "String") },
              { name: "UserIds", type: named("INPUT_OBJECT", "UsersInput") },
              { name: "Tags", type: list(named("SCALAR", "String")) },
            ],
          },
          {
            kind: "INPUT_OBJECT",
            name: "UsersInput",
            inputFields: [{ name: "Id", type: list(named("SCALAR", "String")) }],
          },
          { kind: "SCALAR", name: "String" },
          { kind: "SCALAR", name: "Boolean" },
          { kind: "SCALAR", name: "Int" },
        ],
      },
    },
  };
  const SERVICE_RECORD = '{"ItemId":"s1","Name":"Svc","IsActive":true,"Owner":"o","UserIds":null}';

  async function setupService() {
    const { resolvePublishedRecordShape } =
      await import("@/modules/data/data-gateway/utils/published-record-shape");
    const shape = resolvePublishedRecordShape(SERVICE_INTROSPECTION, "Service");
    if (shape.status !== "ok") throw new Error("fixture shape not ok");
    queue("GET", ok(SERVICE_RECORD));
    const result = setup({ target: { itemId: "s1" }, shape });
    await screen.findByLabelText(/^Name/);
    return result;
  }

  it("shows UserIds as a JSON object editor with an example of its published shape", async () => {
    await setupService();
    expect(jsonEditor("UserIds")).toBeInTheDocument();
    expect(screen.getByText('{"Id":["Sample text"]}')).toBeInTheDocument();
  });

  it('saves {"Id": ["u1"]} as {"UserIds":{"Id":["u1"]}}', async () => {
    queue("PATCH", ok('{"acknowledged":true,"itemId":"s1"}'));
    await setupService();
    type(jsonEditor("UserIds"), '{"Id": ["u1"]}');
    await waitFor(() => expect(saveButton()).toBeEnabled());
    fireEvent.click(saveButton());
    await waitFor(() => expect(patches()).toHaveLength(1));
    expect(patches()[0].body).toBe('{"UserIds":{"Id": ["u1"]}}');
  });

  it.each([
    ["[]", "Enter a JSON object."],
    ["[{}, {}]", "Enter a JSON object."],
    ['{"Id": "u1"}', "Id must be a JSON array."],
  ])(
    "regression: %s for the object field shows '%s', disables Save and sends nothing",
    async (text, message) => {
      await setupService();
      type(jsonEditor("UserIds"), text);
      expect(await screen.findByText(message)).toBeInTheDocument();
      expect(saveButton()).toBeDisabled();
      fireEvent.click(saveButton());
      expect(patches()).toHaveLength(0);
    },
  );
});
