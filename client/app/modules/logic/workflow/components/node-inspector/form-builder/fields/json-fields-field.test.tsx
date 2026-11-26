import React from "react";
import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import type {
  FieldSchema,
  JsonFieldGroup,
  JsonFieldRow,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import { FIELD_COMPONENTS_REGISTRY } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/fields";
import { JsonFieldsField } from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/json-fields-field";
import {
  buildJsonFieldsPayload,
  parseJsonFieldsPayload,
  setPathValue,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/json-fields-payload";
import {
  REMOTE_SEARCH_DEBOUNCE_MS,
  REMOTE_SEARCH_PAGE_SIZE,
  REMOTE_SEARCH_SCROLL_THRESHOLD_PX,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/fields/remote-search.constants";

vi.mock("@/modules/logic/services/secret.service", async () => {
  const actual = await import("@/modules/logic/services/secret.service");
  const { mockSecretService } = await import("@/modules/logic/proxy/test-support/mock-secret-service");
  return { ...actual, secretService: mockSecretService };
});

// Render counter (§5): counts each value input's expression-highlighter renders by its aria-label.
const highlighterRenders = vi.hoisted(() => new Map<string, number>());
vi.mock("@/modules/logic/workflow/components/node-inspector/form-builder/utils/expression-highlighter", async (importOriginal) => {
  const actual = await importOriginal<typeof import("@/modules/logic/workflow/components/node-inspector/form-builder/utils/expression-highlighter")>();
  const Counting = (props: React.ComponentProps<typeof actual.ExpressionHighlighter>) => {
    const name = String((props.children.props as Record<string, unknown>)["aria-label"] ?? "");
    highlighterRenders.set(name, (highlighterRenders.get(name) ?? 0) + 1);
    return <actual.ExpressionHighlighter {...props} />;
  };
  return { ...actual, ExpressionHighlighter: Counting };
});

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const cfg: any = { tenantId: "pk", workflowId: "wf", nodeId: "n1" };

const buildRows = () => (): Array<JsonFieldRow | JsonFieldGroup> => [
  { key: "organizationId", kind: "text", defaultValue: "", required: true },
  {
    key: "email",
    kind: "text",
    defaultValue: "",
    required: true,
    info: "The user's email",
  },
  { key: "roles", kind: "list", defaultValue: [] },
  {
    group: "paging",
    info: "Page settings",
    rows: [
      { key: "page", kind: "int", defaultValue: 0 },
      { key: "pageSize", kind: "int", defaultValue: 10 },
    ],
  },
  { key: "notifyUser", kind: "bool", defaultValue: true },
  {
    key: "roleMode",
    kind: "enum",
    defaultValue: "add",
    options: [
      { value: "add", label: "Add", description: "Keep the existing roles" },
      { value: "replace", label: "Replace" },
    ],
  },
  { key: "userName", kind: "text", defaultValue: "", optional: true },
  { key: "phoneNumber", kind: "text", defaultValue: "", optional: true },
];

const makeField = (extra: Partial<FieldSchema> = {}): FieldSchema => ({
  id: "ops",
  key: "payload",
  type: "json-fields",
  label: "Fields",
  rows: buildRows(),
  ...extra,
});

/** The payload's leaves by path (`key`, or `group.key`); lists are leaves. */
const leaves = (values: Record<string, unknown>, prefix = ""): Record<string, unknown> =>
  Object.entries(values).reduce<Record<string, unknown>>((all, [key, value]) => {
    const path = prefix + key;
    if (value && typeof value === "object" && !Array.isArray(value)) {
      return { ...all, ...leaves(value as Record<string, unknown>, `${path}.`) };
    }
    return { ...all, [path]: value };
  }, {});

/** The leaves that differ between two payloads, the previous one read with every row's default. */
const changedLeaves = (field: FieldSchema, data: Record<string, unknown>, previous: unknown, next: string) => {
  const items = field.rows?.(data, {}) ?? [];
  const before = leaves(parseJsonFieldsPayload(buildJsonFieldsPayload(items, parseJsonFieldsPayload(previous))));
  const after = leaves(parseJsonFieldsPayload(next));
  return Object.fromEntries(
    Object.entries(after).filter(([path, value]) => JSON.stringify(before[path]) !== JSON.stringify(value)),
  );
};

/** Initial row values by path, as a saved payload. */
const payloadOf = (initial: Record<string, unknown>) =>
  JSON.stringify(Object.entries(initial).reduce((values, [path, value]) => setPathValue(values, path, value), {}));

/**
 * Holds the node data and saves the payload, as the form builder does. `spy` gets the leaves each write
 * changed, `saved` the payload text itself.
 */
const Harness = ({
  field,
  initial,
  spy,
  saved,
  readOnly,
}: {
  field: FieldSchema;
  initial: Record<string, unknown>;
  spy: (patch: Record<string, unknown>) => void;
  saved: (payload: string) => void;
  readOnly?: boolean;
}) => {
  const [data, setData] = React.useState<Record<string, unknown>>(() => ({ payload: payloadOf(initial) }));
  return (
    <JsonFieldsField
      field={field}
      value={undefined}
      data={data}
      config={cfg}
      readOnly={readOnly}
      onChange={(payload) => {
        saved(payload as string);
        spy(changedLeaves(field, data, data.payload, payload as string));
        setData((prev) => ({ ...prev, payload }));
      }}
    />
  );
};

const setup = (opts: { field?: FieldSchema; initial?: Record<string, unknown>; readOnly?: boolean } = {}) => {
  const spy = vi.fn();
  const saved = vi.fn();
  const view = renderWithProviders(
    <Harness
      field={opts.field ?? makeField()}
      initial={opts.initial ?? {}}
      spy={spy}
      saved={saved}
      readOnly={opts.readOnly}
    />,
  );
  return { spy, saved, ...view };
};

const block = () => screen.getByRole("group", { name: "Fields" });
const lineElements = () => Array.from(block().querySelectorAll("[data-json-line]")) as HTMLElement[];
/** A row by its key; a group's row is matched by its path's last part (`json-row-<group>.<key>`). */
const ROW_TEST_ID_PREFIX = "json-row-";
const rowTestId = (key: string) => (testId: string) => {
  if (!testId.startsWith(ROW_TEST_ID_PREFIX) || !testId.endsWith(key)) return false;
  const group = testId.slice(ROW_TEST_ID_PREFIX.length, testId.length - key.length);
  return group === "" || /^\w+\.$/.test(group);
};
const lineOf = (key: string) => screen.getByTestId(rowTestId(key)).closest("[data-json-line]") as HTMLElement;
const rowOf = (key: string) => screen.getByTestId(rowTestId(key));
const chipInput = (label: string) => screen.getByRole("textbox", { name: `Add a value to ${label}` }) as HTMLInputElement;
const textInput = (label: string) => screen.getByRole("textbox", { name: label }) as HTMLTextAreaElement;
const fxButton = (label: string) => screen.getByRole("button", { name: `Use an expression for ${label}` });

const transfer = (types: string[], text = "") => ({
  types,
  getData: (type: string) => (type === "text/plain" ? text : ""),
  dropEffect: "none",
});

afterEach(() => {
  vi.useRealTimers();
  highlighterRenders.clear();
});

describe("remote-search constants", () => {
  // C8 (D5): conditional-multiselect now imports these; its values are unchanged.
  it("keeps the shared paging rules", () => {
    expect(REMOTE_SEARCH_PAGE_SIZE).toBe(20);
    expect(REMOTE_SEARCH_DEBOUNCE_MS).toBe(500);
    expect(REMOTE_SEARCH_SCROLL_THRESHOLD_PX).toBe(32);
  });
});

describe("JsonFieldsField", () => {
  it("H1: renders through the registry as a numbered block with braces, a nested group and commas", () => {
    expect(FIELD_COMPONENTS_REGISTRY["json-fields"]).toBe(JsonFieldsField);
    setup();
    const lines = lineElements();
    expect(lines).toHaveLength(12);
    expect(lines.map((line) => line.firstElementChild?.textContent)).toEqual(
      Array.from({ length: 12 }, (_, i) => String(i + 1)),
    );
    expect(lines[0].textContent).toBe("1{");
    expect(lines[11].textContent).toBe("12}");
    expect(lines[4].textContent).toContain('"paging":{');
    expect(lines[7].textContent).toBe("8},");
    expect(lines[10].textContent).toContain("// add:");

    const hasComma = (key: string) => within(lineOf(key)).queryByText(",") !== null;
    for (const key of ["organizationId", "email", "roles", "page", "notifyUser"]) {
      expect(hasComma(key)).toBe(true);
    }
    // The last row of the group and of the block have none.
    expect(hasComma("pageSize")).toBe(false);
    expect(hasComma("roleMode")).toBe(false);
    // Rows are indented one level, group rows two.
    expect(lineOf("email").lastElementChild?.className).toContain("pl-[18px]");
    expect(lineOf("page").lastElementChild?.className).toContain("pl-9");
    // The key carries the required marker; values use the JSON text colour.
    const key = within(rowOf("email")).getByText("\"email\"");
    expect(key?.className).toContain("after:content-['*']");
    expect(block().className).toContain("font-mono");
  });

  it("H2: stores typed and dropped text exactly, with the variable picker available", () => {
    const { spy } = setup();
    fireEvent.change(textInput("email"), { target: { value: "{{ $json.email }} (work)" } });
    expect(spy).toHaveBeenLastCalledWith({ email: "{{ $json.email }} (work)" });
    expect(within(rowOf("email")).getByRole("button", { name: /insert a configuration variable/i })).toBeTruthy();
    expect(textInput("email").placeholder).toBe("required");
    expect(textInput("email").className).toContain("placeholder:text-red-500/70");

    // Before the author has been in the input, a drop on the row or on the input appends with a space.
    fireEvent.drop(rowOf("email"), { dataTransfer: transfer(["text/plain"], "{{ $json.extra }}") });
    expect(spy).toHaveBeenLastCalledWith({ email: "{{ $json.email }} (work) {{ $json.extra }}" });
    fireEvent.drop(textInput("organizationId"), { dataTransfer: transfer(["text/plain"], "{{ $json.orgId }}") });
    expect(spy).toHaveBeenLastCalledWith({ organizationId: "{{ $json.orgId }}" });
  });

  it("H2: a drop lands at the caret the author left in the value, also after the input lost focus", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const { spy } = setup({ initial: { email: "ab@x.io" } });
      const input = textInput("email");
      input.focus();
      input.setSelectionRange(2, 2);
      input.blur();
      fireEvent.drop(input, { dataTransfer: transfer(["text/plain"], "{{ $json.tag }}") });
      expect(spy).toHaveBeenLastCalledWith({ email: "ab{{ $json.tag }}@x.io" });
      await act(async () => {
        vi.runAllTimers();
      });
      // Focus returns with the caret after the dropped text.
      expect(document.activeElement).toBe(textInput("email"));
      expect(textInput("email").selectionStart).toBe(2 + "{{ $json.tag }}".length);

      // A selection is replaced, and a drop elsewhere on the row uses the same caret.
      textInput("email").setSelectionRange(0, 2);
      fireEvent.drop(rowOf("email"), { dataTransfer: transfer(["text/plain"], "X") });
      expect(spy).toHaveBeenLastCalledWith({ email: "X{{ $json.tag }}@x.io" });
    } finally {
      vi.useRealTimers();
    }
  });

  it("H2: highlights a row while text is dragged over it", () => {
    setup();
    fireEvent.dragOver(rowOf("email"), { dataTransfer: transfer(["text/plain"], "x") });
    expect(rowOf("email").className).toContain("bg-primary/10");
    // The value box shows during the drag, so the target is visible without focus.
    expect(rowOf("email").getAttribute("data-dragover")).toBe("true");
    fireEvent.dragLeave(rowOf("email"), { relatedTarget: document.body });
    expect(rowOf("email").className).not.toContain("bg-primary/10");
  });

  it("C11: keeps quotes, backslashes, pasted newlines and long text unchanged on one line", () => {
    const { spy } = setup();
    const value = `say "hi" \\ there\nsecond line ${"x".repeat(400)}`;
    fireEvent.change(textInput("organizationId"), { target: { value } });
    expect(spy).toHaveBeenLastCalledWith({ organizationId: value });
    const input = textInput("organizationId");
    expect(input.value).toBe(value);
    expect(input.getAttribute("wrap")).toBe("off");
    expect(input.rows).toBe(1);
    // The input grows with its text; the whole block scrolls sideways instead of the input.
    expect(input.className).toContain("overflow-hidden");
    expect(input.className).toContain("whitespace-pre");
    expect(block().firstElementChild?.className).toContain("overflow-x-auto");
  });

  it("H3: Enter adds typed text as a chip, trimmed and once; × and Backspace remove chips", async () => {
    const user = userEvent.setup();
    const { spy } = setup();
    const input = chipInput("roles");
    expect(input.placeholder).toBe("add…");
    await user.type(input, "  editor  {Enter}");
    expect(spy).toHaveBeenLastCalledWith({ roles: ["editor"] });
    expect(chipInput("roles").value).toBe("");
    // `{{` types one literal `{` in user-event.
    await user.type(chipInput("roles"), "{{{{ $json.role }}{Enter}");
    expect(spy).toHaveBeenLastCalledWith({ roles: ["editor", "{{ $json.role }}"] });
    // An expression chip is marked as one.
    expect(within(rowOf("roles")).getByText("{{ $json.role }}").closest("[data-json-chip]")?.className).toContain("bg-primary/10");

    spy.mockClear();
    await user.type(chipInput("roles"), "editor{Enter}");
    await user.type(chipInput("roles"), "   {Enter}");
    expect(spy).not.toHaveBeenCalled();

    await user.click(screen.getByRole("button", { name: "Remove editor" }));
    expect(spy).toHaveBeenLastCalledWith({ roles: ["{{ $json.role }}"] });
    chipInput("roles").focus();
    await user.keyboard("{Backspace}");
    expect(spy).toHaveBeenLastCalledWith({ roles: [] });
  });

  it("H3: text left in a chip input is added when it loses focus", () => {
    const { spy } = setup();
    fireEvent.change(chipInput("roles"), { target: { value: "viewer" } });
    expect(spy).not.toHaveBeenCalled();
    fireEvent.blur(chipInput("roles"));
    expect(spy).toHaveBeenLastCalledWith({ roles: ["viewer"] });
  });

  it("H3: a drop on a list adds the dropped text as one chip", () => {
    const { spy } = setup({ initial: { roles: ["editor"] } });
    fireEvent.drop(rowOf("roles"), { dataTransfer: transfer(["text/plain"], "{{ $json.role }}") });
    expect(spy).toHaveBeenLastCalledWith({ roles: ["editor", "{{ $json.role }}"] });
    spy.mockClear();
    fireEvent.drop(rowOf("roles"), { dataTransfer: transfer(["text/plain"], "editor") });
    expect(spy).not.toHaveBeenCalled();
  });

  it("saves the whole payload as template text: fx lists, switches and numbers bare, text quoted", async () => {
    const user = userEvent.setup();
    const { saved } = setup({ initial: { roles: "{{ $json.roles }}", "paging.page": "{{ $json.p }}" } });
    fireEvent.change(textInput("email"), { target: { value: 'a"b {{ $json.x }}' } });
    const text = saved.mock.lastCall![0] as string;
    expect(text).toContain('"roles": {{ $json.roles }}');
    expect(text).toContain('"page": {{ $json.p }}');
    expect(text).toContain('"email": "a\\"b {{ $json.x }}"');
    expect(parseJsonFieldsPayload(text)).toEqual({
      organizationId: "",
      email: 'a"b {{ $json.x }}',
      roles: "{{ $json.roles }}",
      paging: { page: "{{ $json.p }}", pageSize: 10 },
      notifyUser: true,
      roleMode: "add",
      userName: "",
      phoneNumber: "",
    });
    // An fx value that is not one whole expression is saved as a string.
    await user.click(fxButton("notifyUser"));
    fireEvent.change(textInput("notifyUser"), { target: { value: "{{ $json.a }} x" } });
    expect(saved.mock.lastCall![0]).toContain('"notifyUser": "{{ $json.a }} x"');
  });

  it("H5: flips a bool by click and Space, stores a typed number and an enum option", async () => {
    const user = userEvent.setup();
    const { spy } = setup();
    const toggle = screen.getByRole("switch", { name: "notifyUser" });
    expect(toggle.textContent).toBe("true");
    await user.click(toggle);
    expect(spy).toHaveBeenLastCalledWith({ notifyUser: false });
    toggle.focus();
    await user.keyboard(" ");
    expect(spy).toHaveBeenLastCalledWith({ notifyUser: true });
    await user.keyboard("{Enter}");
    expect(spy).toHaveBeenLastCalledWith({ notifyUser: false });

    fireEvent.change(screen.getByRole("textbox", { name: "page" }), { target: { value: "3" } });
    expect(spy).toHaveBeenLastCalledWith({ "paging.page": 3 });

    await user.click(screen.getByRole("button", { name: "roleMode" }));
    expect(screen.getByText("Keep the existing roles")).toBeTruthy();
    await user.click(screen.getByRole("option", { name: /Replace/ }));
    expect(spy).toHaveBeenLastCalledWith({ roleMode: "replace" });
    expect(screen.queryByRole("option", { name: /Replace/ })).toBeNull();
  });

  it("D8: an int input writes nothing while empty or partial, and the default on blur", () => {
    const { spy } = setup({ initial: { "paging.pageSize": 25 } });
    const input = screen.getByRole("textbox", { name: "pageSize" }) as HTMLInputElement;
    fireEvent.change(input, { target: { value: "" } });
    fireEvent.change(input, { target: { value: "-" } });
    expect(spy).not.toHaveBeenCalled();
    fireEvent.change(input, { target: { value: "" } });
    fireEvent.blur(input);
    expect(spy).toHaveBeenLastCalledWith({ "paging.pageSize": 10 });
    expect(input.value).toBe("10");
  });

  it("H6: fx toggles a row to an expression and back to its default; drops and {{ switch to fx", async () => {
    const user = userEvent.setup();
    const { spy } = setup();
    const fx = fxButton("notifyUser");
    expect(fx.getAttribute("aria-pressed")).toBe("false");
    await user.click(fx);
    expect(spy).toHaveBeenLastCalledWith({ notifyUser: "" });
    expect(fxButton("notifyUser").getAttribute("aria-pressed")).toBe("true");
    expect(textInput("notifyUser").placeholder).toBe("{{ expression }}");
    expect(textInput("notifyUser").closest(".bg-primary\\/10")).toBeTruthy();
    fireEvent.change(textInput("notifyUser"), { target: { value: "{{ $json.notify }}" } });
    expect(spy).toHaveBeenLastCalledWith({ notifyUser: "{{ $json.notify }}" });
    await user.click(fxButton("notifyUser"));
    expect(spy).toHaveBeenLastCalledWith({ notifyUser: true });
    expect(screen.getByRole("switch", { name: "notifyUser" })).toBeTruthy();

    // Example 2: list fx on, a drop, fx off.
    await user.click(fxButton("roles"));
    expect(spy).toHaveBeenLastCalledWith({ roles: "" });
    fireEvent.drop(rowOf("roles"), { dataTransfer: transfer(["text/plain"], "{{ $json.roles }}") });
    expect(spy).toHaveBeenLastCalledWith({ roles: "{{ $json.roles }}" });
    await user.click(fxButton("roles"));
    expect(spy).toHaveBeenLastCalledWith({ roles: [] });

    // A drop on an int row replaces its value with the expression.
    fireEvent.drop(rowOf("pageSize"), { dataTransfer: transfer(["text/plain"], "{{ $json.size }}") });
    expect(spy).toHaveBeenLastCalledWith({ "paging.pageSize": "{{ $json.size }}" });
    expect(textInput("pageSize").value).toBe("{{ $json.size }}");

    // Example 3: typing {{ in an int row carries the text into fx.
    const page = screen.getByRole("textbox", { name: "page" });
    page.focus();
    fireEvent.change(page, { target: { value: "{{" } });
    expect(spy).toHaveBeenLastCalledWith({ "paging.page": "{{" });
    expect(textInput("page").value).toBe("{{");
    expect(fxButton("page").getAttribute("aria-pressed")).toBe("true");
    expect(document.activeElement).toBe(textInput("page"));
  });

  it("H7: string values of list, bool and int rows and non-option enum strings open in fx", () => {
    setup({
      initial: { roles: "{{ $json.roles }}", notifyUser: "{{ $json.n }}", "paging.page": "{{ $json.p }}", roleMode: "" },
    });
    for (const key of ["roles", "notifyUser", "page", "roleMode"]) {
      expect(fxButton(key).getAttribute("aria-pressed")).toBe("true");
    }
    expect(textInput("roles").value).toBe("{{ $json.roles }}");
    expect(textInput("roleMode").value).toBe("");
    // Text rows have no fx toggle.
    expect(screen.queryByRole("button", { name: "Use an expression for email" })).toBeNull();
  });

  it("H8: lists empty optional rows on // add:, shows and focuses one, and × hides it again", async () => {
    const user = userEvent.setup();
    const { spy } = setup({ initial: { phoneNumber: "+100" } });
    // A stored optional value shows its row.
    expect(rowOf("phoneNumber")).toBeTruthy();
    const addLine = lineElements()[lineElements().length - 2];
    expect(within(addLine).getByRole("button", { name: "userName" })).toBeTruthy();
    expect(within(addLine).queryByRole("button", { name: "phoneNumber" })).toBeNull();

    await user.click(within(addLine).getByRole("button", { name: "userName" }));
    expect(document.activeElement).toBe(textInput("userName"));
    expect(spy).not.toHaveBeenCalled();
    await user.keyboard("ana");
    expect(spy).toHaveBeenLastCalledWith({ userName: "ana" });

    await user.click(screen.getByRole("button", { name: "Remove userName" }));
    expect(spy).toHaveBeenLastCalledWith({ userName: "" });
    expect(screen.queryByTestId("json-row-userName")).toBeNull();
    // Keyboard focus moves to the row's // add: button.
    expect(document.activeElement?.textContent).toBe("userName");
    await user.click(screen.getByRole("button", { name: "Remove phoneNumber" }));
    expect(spy).toHaveBeenLastCalledWith({ phoneNumber: "" });
    const finalAdd = lineElements()[lineElements().length - 2];
    expect(within(finalAdd).getAllByRole("button").map((b) => b.textContent)).toEqual(["userName", "phoneNumber"]);
  });

  it("every row that is not required has ×, which moves it to // add: until added again", async () => {
    const user = userEvent.setup();
    const { spy } = setup({ initial: { notifyUser: false } });
    expect(screen.queryByRole("button", { name: "Remove email" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Remove organizationId" })).toBeNull();
    await user.click(screen.getByRole("button", { name: "Remove notifyUser" }));
    expect(spy).toHaveBeenLastCalledWith({ notifyUser: true });
    expect(screen.queryByTestId("json-row-notifyUser")).toBeNull();
    expect(document.activeElement?.textContent).toBe("notifyUser");
    await user.click(screen.getByRole("button", { name: "notifyUser" }));
    expect(screen.getByRole("switch", { name: "notifyUser" })).toBeTruthy();
  });

  it("Example 7: one edit writes once and changes only that key", async () => {
    const user = userEvent.setup();
    const { spy } = setup();
    await user.type(chipInput("roles"), "editor{Enter}");
    expect(spy).toHaveBeenCalledTimes(1);
    expect(spy.mock.calls[0][0]).toEqual({ roles: ["editor"] });
  });

  it("§5 / D2: typing in one row re-renders no other row", () => {
    setup();
    fireEvent.change(textInput("email"), { target: { value: "a" } });
    highlighterRenders.clear();
    fireEvent.change(textInput("email"), { target: { value: "ab" } });
    fireEvent.change(textInput("email"), { target: { value: "abc" } });
    expect(highlighterRenders.get("email")).toBeGreaterThanOrEqual(2);
    expect(highlighterRenders.get("organizationId") ?? 0).toBe(0);
  });

  it("C4: shows defaults for missing and null values without writing them", async () => {
    const { spy } = setup({ initial: { notifyUser: null, "paging.page": null, roles: null } });
    await act(async () => {});
    expect(screen.getByRole("switch", { name: "notifyUser" }).textContent).toBe("true");
    expect((screen.getByRole("textbox", { name: "page" }) as HTMLInputElement).value).toBe("0");
    expect((screen.getByRole("textbox", { name: "pageSize" }) as HTMLInputElement).value).toBe("10");
    expect(screen.getByRole("button", { name: "roleMode" }).textContent).toContain('"add"');
    expect(chipInput("roles").value).toBe("");
    expect(spy).not.toHaveBeenCalled();
  });

  it("C5: read-only disables every control and never writes", async () => {
    const user = userEvent.setup();
    const { spy } = setup({ readOnly: true, initial: { roles: ["editor"] } });
    const controls = within(block()).getAllByRole("button");
    for (const control of controls) {
      expect((control as HTMLButtonElement).disabled).toBe(true);
    }
    for (const input of within(block()).getAllByRole("textbox")) {
      expect((input as HTMLInputElement).disabled).toBe(true);
    }
    expect(within(block()).getByRole("switch", { name: "notifyUser" })).toHaveProperty("disabled", true);
    expect(screen.queryByRole("button", { name: /insert a configuration variable/i })).toBeNull();

    await user.type(chipInput("roles"), "x{Enter}");
    fireEvent.dragOver(rowOf("email"), { dataTransfer: transfer(["text/plain"], "x") });
    expect(rowOf("email").className).not.toContain("bg-primary/10");
    fireEvent.drop(rowOf("email"), { dataTransfer: transfer(["text/plain"], "x") });
    fireEvent.drop(rowOf("page"), { dataTransfer: transfer(["text/plain"], "x") });
    fireEvent.drop(rowOf("roles"), { dataTransfer: transfer(["text/plain"], "x") });
    expect(spy).not.toHaveBeenCalled();
  });

  it("C5: a disabled field behaves as read-only", () => {
    const { spy } = setup({ field: makeField({ disabled: true }) });
    expect(textInput("email").disabled).toBe(true);
    fireEvent.click(screen.getByRole("switch", { name: "notifyUser" }));
    expect(spy).not.toHaveBeenCalled();
  });

  it("C6: renders rows with {} when rowsContext rejects, and never retries in the mount", async () => {
    const rowsContext = vi.fn().mockRejectedValue(new Error("config down"));
    const rows = vi.fn((_data: Record<string, unknown>, context: Record<string, unknown>): JsonFieldRow[] => [
      { key: "organizationId", kind: "text", defaultValue: "", required: context.multi === true },
    ]);
    setup({ field: makeField({ rows, rowsContext }) });
    await act(async () => {});
    expect(rowsContext).toHaveBeenCalledTimes(1);
    expect(rowsContext).toHaveBeenCalledWith(cfg);
    expect(rows).toHaveBeenLastCalledWith(expect.anything(), {});
    fireEvent.change(textInput("organizationId"), { target: { value: "x" } });
    await act(async () => {});
    expect(rowsContext).toHaveBeenCalledTimes(1);
    expect(textInput("organizationId")).toBeTruthy();
  });

  it("C6: uses {} while rowsContext is slow, then the resolved context", async () => {
    let resolve: (value: Record<string, unknown>) => void = () => {};
    const rowsContext = vi.fn(() => new Promise<Record<string, unknown>>((r) => (resolve = r)));
    const rows = (_data: Record<string, unknown>, context: Record<string, unknown>): JsonFieldRow[] => [
      { key: "organizationId", kind: "text", defaultValue: "", required: context.multi === true },
    ];
    setup({ field: makeField({ rows, rowsContext }) });
    expect(textInput("organizationId").placeholder).toBe("empty");
    await waitFor(() => expect(rowsContext).toHaveBeenCalledTimes(1));
    expect(textInput("organizationId").placeholder).toBe("empty");
    await act(async () => resolve({ multi: true }));
    await waitFor(() => expect(textInput("organizationId").placeholder).toBe("required"));
    expect(rowsContext).toHaveBeenCalledTimes(1);
  });

  it("C7: ignores dropped files and HTML-only drags", () => {
    const { spy } = setup();
    for (const key of ["email", "page", "roles"]) {
      fireEvent.dragOver(rowOf(key), { dataTransfer: transfer(["Files"]) });
      expect(rowOf(key).className).not.toContain("bg-primary/10");
      fireEvent.drop(rowOf(key), { dataTransfer: transfer(["Files"]) });
      fireEvent.drop(rowOf(key), { dataTransfer: transfer(["text/html"]) });
    }
    fireEvent.drop(textInput("email"), { dataTransfer: transfer(["Files"]) });
    expect(spy).not.toHaveBeenCalled();
  });

  it("H13: reaches every control with Tab in line order, and Escape returns focus to the opener", async () => {
    const user = userEvent.setup();
    const { spy } = setup({ field: makeField({ variablePicker: false }) });
    textInput("organizationId").focus();
    const order: string[] = [];
    for (let i = 0; i < 19; i++) {
      const el = document.activeElement as HTMLElement;
      order.push(el.getAttribute("aria-label") ?? el.textContent ?? "");
      await user.tab();
    }
    expect(order).toEqual([
      "organizationId",
      "email",
      "Add a value to roles",
      "Use an expression for roles",
      "Remove roles",
      "page",
      "Use an expression for page",
      "Remove page",
      "pageSize",
      "Use an expression for pageSize",
      "Remove pageSize",
      "notifyUser",
      "Use an expression for notifyUser",
      "Remove notifyUser",
      "roleMode",
      "Use an expression for roleMode",
      "Remove roleMode",
      "userName",
      "phoneNumber",
    ]);

    const enumTrigger = screen.getByRole("button", { name: "roleMode" });
    enumTrigger.focus();
    await user.keyboard("{Enter}");
    expect(await screen.findByRole("option", { name: /Replace/ })).toBeTruthy();
    await user.keyboard("{ArrowDown}{Enter}");
    expect(spy).toHaveBeenLastCalledWith({ roleMode: "replace" });
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole("button", { name: "roleMode" })));
  });

  it("H8: an optional row stays shown while edited, also when it turns empty or switches to fx", async () => {
    const user = userEvent.setup();
    const rows = (): JsonFieldRow[] => [
      { key: "userName", kind: "text", defaultValue: "", optional: true },
      { key: "limit", kind: "int", defaultValue: 0, optional: true },
    ];
    const { spy } = setup({ field: makeField({ rows }), initial: { userName: "ana", limit: 5 } });
    fireEvent.change(textInput("userName"), { target: { value: "" } });
    expect(spy).toHaveBeenLastCalledWith({ userName: "" });
    expect(rowOf("userName")).toBeTruthy();

    await user.click(fxButton("limit"));
    expect(spy).toHaveBeenLastCalledWith({ limit: "" });
    expect(textInput("limit")).toBeTruthy();
    expect(document.activeElement).toBe(textInput("limit"));
    await user.click(screen.getByRole("button", { name: "Remove limit" }));
    expect(spy).toHaveBeenLastCalledWith({ limit: 0 });
    expect(screen.queryByTestId("json-row-limit")).toBeNull();
  });

  it("shows duplicate stored list values once, without writing", async () => {
    const { spy } = setup({ initial: { roles: ["editor", "editor", "x"] } });
    await act(async () => {});
    expect(within(rowOf("roles")).getAllByText("editor")).toHaveLength(1);
    expect(spy).not.toHaveBeenCalled();
  });

  it("H2: highlights {{$...}} expressions in a text row", () => {
    setup({ initial: { email: "{{$json.input.email}} (work)" } });
    const overlay = rowOf("email").querySelector('[aria-hidden="true"]');
    const highlighted = Array.from(overlay?.querySelectorAll("span") ?? []).find(
      (span) => span.textContent === "{{$json.input.email}}",
    );
    expect(highlighted?.className).toMatch(/text-(green|red)-700/);
  });
});
