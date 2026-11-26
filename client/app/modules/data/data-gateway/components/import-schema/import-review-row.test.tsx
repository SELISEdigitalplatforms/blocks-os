import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { ImportReviewRow } from "@/modules/data/data-gateway/components/import-schema/import-review-row";
import { previewRow } from "@/modules/data/data-gateway/components/import-schema/fixtures";
import type { ISchemaImportPreviewRow } from "@/modules/data/data-gateway/models/schema-import-export-notification";

// Monaco as spies: what loaded, and one element per mounted diff editor with its texts and accessible names.
const monaco = vi.hoisted(() => ({ loads: [] as string[] }));
vi.mock("@/lib/monaco-bundled", () => {
  monaco.loads.push("@/lib/monaco-bundled");
  return {};
});
vi.mock("@monaco-editor/react", () => {
  monaco.loads.push("@monaco-editor/react");
  return {
    DiffEditor: ({
      original,
      modified,
      language,
      options,
    }: {
      original: string;
      modified: string;
      language: string;
      options: { originalAriaLabel: string; modifiedAriaLabel: string };
    }) => (
      <div
        data-testid="mock-diff-editor"
        data-language={language}
        data-original-label={options.originalAriaLabel}
        data-modified-label={options.modifiedAriaLabel}
      >
        <pre data-testid="diff-original">{original}</pre>
        <pre data-testid="diff-modified">{modified}</pre>
      </div>
    ),
  };
});

const renderRow = (
  row: ISchemaImportPreviewRow,
  props: Partial<Parameters<typeof ImportReviewRow>[0]> = {},
) => {
  const onCheckedChange = vi.fn();
  const onExpandedChange = vi.fn();
  const view = render(
    <ul>
      <ImportReviewRow
        row={row}
        checked
        expanded={false}
        onCheckedChange={onCheckedChange}
        onExpandedChange={onExpandedChange}
        {...props}
      />
    </ul>,
  );
  return { ...view, onCheckedChange, onExpandedChange };
};

describe("ImportReviewRow", () => {
  it("reports a tick by click and by Space on its checkbox (C13)", async () => {
    const user = userEvent.setup();
    const { onCheckedChange } = renderRow(previewRow({ schemaName: "Customer" }));
    await user.click(screen.getByRole("checkbox", { name: "Customer" }));
    expect(onCheckedChange).toHaveBeenLastCalledWith(false);
    screen.getByRole("checkbox", { name: "Customer" }).focus();
    await user.keyboard(" ");
    expect(onCheckedChange).toHaveBeenCalledTimes(2);
  });

  it("disables a blocked row's checkbox and shows its reason (C1)", () => {
    renderRow(
      previewRow({ schemaName: "Old", status: "blocked", reasonCode: "reservedCollectionName" }),
      { checked: false },
    );
    expect(screen.getByRole("checkbox", { name: "Old" })).toBeDisabled();
    expect(screen.getByText("Its collection name is reserved.")).toBeInTheDocument();
  });

  it("shows a generic reason for an unknown code", () => {
    renderRow(previewRow({ schemaName: "Old", status: "blocked", reasonCode: "somethingNew" }), {
      checked: false,
    });
    expect(screen.getByText("This schema cannot be imported.")).toBeInTheDocument();
  });

  it("asks to expand a Changed row and shows its changes when expanded (H3)", async () => {
    const user = userEvent.setup();
    const changed = previewRow({
      schemaName: "Order",
      status: "changed",
      changes: [
        {
          field: "validation:email:Regex",
          label: "",
          kind: "removed",
          mine: "^a$",
          incoming: null,
        },
      ],
    });
    const { onExpandedChange, rerender } = renderRow(changed);
    expect(screen.queryByTestId("import-review-change")).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Show changes for Order" }));
    expect(onExpandedChange).toHaveBeenCalledWith(true);

    rerender(
      <ul>
        <ImportReviewRow
          row={changed}
          checked
          expanded
          onCheckedChange={vi.fn()}
          onExpandedChange={vi.fn()}
        />
      </ul>,
    );
    const group = screen.getByTestId("import-review-group-validations");
    expect(within(group).getByText("Validation rules")).toBeInTheDocument();
    expect(within(group).getByText("Rule Regex on email")).toBeInTheDocument();
    expect(within(group).getByText("Removed")).toBeInTheDocument();
    expect(within(group).getByText("^a$")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Hide changes for Order" })).toHaveAttribute(
      "aria-expanded",
      "true",
    );
  });

  it("shows not set for a removed change without a current value", () => {
    renderRow(
      previewRow({
        schemaName: "Order",
        status: "changed",
        changes: [{ field: "index:i_1", label: "", kind: "removed", mine: null, incoming: null }],
      }),
      { expanded: true },
    );
    expect(screen.getByText("not set")).toBeInTheDocument();
  });
});

const changed = (
  changes: ISchemaImportPreviewRow["changes"],
  extra: Partial<ISchemaImportPreviewRow> = {},
): ISchemaImportPreviewRow =>
  previewRow({ schemaName: "Order", status: "changed", changes, ...extra });

const enumChange = {
  field: "field:status.enumValues",
  label: "",
  kind: "changed" as const,
  mine: '["draft","live"]',
  incoming: '["draft","live","archived"]',
};
const descriptionChange = {
  field: "schema:description",
  label: "",
  kind: "changed" as const,
  mine: "Orders",
  incoming: "Orders\nSecond line",
};
const editors = () => screen.queryAllByTestId("mock-diff-editor");

describe("ImportReviewRow diffs, readable values and Compare JSON (#132)", () => {
  it("renders nothing of a collapsed row and loads no Monaco module (C10, C12)", () => {
    renderRow(changed([enumChange], { currentJson: "{}", incomingJson: "{}" }));
    expect(screen.queryByTestId("import-review-change")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Compare JSON/ })).not.toBeInTheDocument();
    expect(editors()).toHaveLength(0);
    expect(monaco.loads).toEqual([]);
  });

  it("opens the only diff-type change by itself with pretty JSON and named sides (H2, H3, H11, example 4)", async () => {
    renderRow(changed([enumChange]), { expanded: true });

    const toggle = screen.getByRole("button", { name: "Hide diff for Field status: enum values" });
    expect(toggle).toHaveAttribute("aria-expanded", "true");
    expect(
      within(screen.getByTestId("import-review-change")).getByText("Changed"),
    ).toBeInTheDocument();
    const editor = await screen.findByTestId("mock-diff-editor");
    expect(editors()).toHaveLength(1);
    expect(monaco.loads).toEqual(["@/lib/monaco-bundled", "@monaco-editor/react"]);
    expect(editor).toHaveAttribute("data-language", "json");
    expect(editor).toHaveAttribute(
      "data-original-label",
      "Current value of Field status: enum values",
    );
    expect(editor).toHaveAttribute(
      "data-modified-label",
      "Incoming value of Field status: enum values",
    );
    expect(screen.getByTestId("diff-original").textContent).toBe('[\n  "draft",\n  "live"\n]');
    expect(screen.getByTestId("diff-modified").textContent).toBe(
      '[\n  "draft",\n  "live",\n  "archived"\n]',
    );
  });

  it("keeps a short scalar inline with no toggle and no editor (H4, example 5)", () => {
    renderRow(
      changed([
        { field: "field:total.type", label: "", kind: "changed", mine: "Int", incoming: "Float" },
      ]),
      { expanded: true },
    );
    const item = screen.getByTestId("import-review-change");
    expect(within(item).getByText("Field total: type")).toBeInTheDocument();
    expect(within(item).getByText("Int")).toBeInTheDocument();
    expect(within(item).getByText("Float")).toBeInTheDocument();
    expect(within(item).queryByRole("button")).not.toBeInTheDocument();
    expect(editors()).toHaveLength(0);
  });

  it("with two diff-type changes mounts nothing until one is opened, then one editor per open diff (C11, C17)", async () => {
    const user = userEvent.setup();
    renderRow(changed([enumChange, descriptionChange], { currentJson: "{}", incomingJson: "{}" }), {
      expanded: true,
    });

    const enumToggle = screen.getByRole("button", {
      name: "Show diff for Field status: enum values",
    });
    const descriptionToggle = screen.getByRole("button", { name: "Show diff for description" });
    expect(enumToggle).toHaveAttribute("aria-expanded", "false");
    expect(descriptionToggle).toHaveAttribute("aria-expanded", "false");
    expect(editors()).toHaveLength(0);

    descriptionToggle.focus();
    await user.keyboard("{Enter}");
    expect(await screen.findByTestId("mock-diff-editor")).toHaveAttribute(
      "data-language",
      "plaintext",
    );
    expect(screen.getByTestId("diff-modified").textContent).toBe("Orders\nSecond line");

    screen.getByRole("button", { name: "Show diff for Field status: enum values" }).focus();
    await user.keyboard(" ");
    expect(editors()).toHaveLength(2);
    // Compare JSON never opens by itself.
    expect(screen.getByRole("button", { name: "Compare JSON for Order" })).toHaveAttribute(
      "aria-expanded",
      "false",
    );

    await user.click(screen.getByRole("button", { name: "Hide diff for description" }));
    expect(editors()).toHaveLength(1);
  });

  it("shows Compare JSON as one diff of the pretty-printed states and hides it again (H6, H7, H11)", async () => {
    const user = userEvent.setup();
    renderRow(
      changed(
        [{ field: "field:total.type", label: "", kind: "changed", mine: "Int", incoming: "Float" }],
        {
          currentJson: '{"schema":{"description":"a"}}',
          incomingJson: '{"schema":{"description":"b"}}',
          compareJsonOmitted: false,
        },
      ),
      { expanded: true },
    );

    const button = screen.getByRole("button", { name: "Compare JSON for Order" });
    expect(button).toHaveTextContent("Compare JSON");
    expect(button).toHaveAttribute("aria-expanded", "false");
    // It comes before the groups.
    expect(
      button.compareDocumentPosition(screen.getByTestId("import-review-group-fields")) &
        Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();

    await user.click(button);
    expect(button).toHaveAttribute("aria-expanded", "true");
    expect(button).toHaveTextContent("Hide JSON");
    // The accessible name follows the visible text (WCAG 2.5.3).
    expect(button).toHaveAccessibleName("Hide JSON for Order");
    expect(document.getElementById(button.getAttribute("aria-controls") ?? "")).toContainElement(
      await screen.findByTestId("mock-diff-editor"),
    );
    const editor = screen.getByTestId("mock-diff-editor");
    expect(editor).toHaveAttribute("data-original-label", "Current schema Order");
    expect(editor).toHaveAttribute("data-modified-label", "Incoming schema Order");
    expect(editor).toHaveAttribute("data-language", "json");
    expect(screen.getByTestId("diff-original").textContent).toBe(
      '{\n  "schema": {\n    "description": "a"\n  }\n}',
    );
    expect(screen.getByText("Left: mine (here now), right: incoming (file)")).toBeInTheDocument();

    await user.click(button);
    expect(button).toHaveAttribute("aria-expanded", "false");
    expect(button).toHaveAccessibleName("Compare JSON for Order");
    expect(editors()).toHaveLength(0);
  });

  it("shows the too-large message for an omitted row with no editor (C6, example 8)", async () => {
    const user = userEvent.setup();
    renderRow(changed([descriptionChange, enumChange], { compareJsonOmitted: true }), {
      expanded: true,
    });
    await user.click(screen.getByRole("button", { name: "Compare JSON for Order" }));
    expect(screen.getByText("This schema is too large to compare here.")).toBeInTheDocument();
    expect(editors()).toHaveLength(0);
  });

  it.each([
    ["absent fields (older server)", {}],
    ["null fields", { currentJson: null, incomingJson: null, compareJsonOmitted: false }],
    ["only one side", { currentJson: "{}", incomingJson: null }],
  ])("offers no Compare JSON for %s (C1, C9)", (_, extra) => {
    renderRow(changed([enumChange], extra), { expanded: true });
    expect(screen.queryByRole("button", { name: /Compare JSON/ })).not.toBeInTheDocument();
  });

  it("shows a removed index as readable lines with Show JSON (H8, H9, example 6)", async () => {
    const user = userEvent.setup();
    renderRow(
      changed([
        {
          field: "index:email_1",
          label: "",
          kind: "removed",
          mine: '{"fields":[{"direction":1,"fieldName":"email"}],"isUnique":true,"name":"email_1"}',
          incoming: null,
        },
      ]),
      { expanded: true },
    );
    const item = screen.getByTestId("import-review-change");
    expect(within(item).getByText("Mine (here now)")).toBeInTheDocument();
    const lines = within(item)
      .getAllByRole("definition")
      .map((dd) => `${dd.previousElementSibling?.textContent} ${dd.textContent}`);
    expect(lines).toEqual(["fields: email (ascending)", "unique: Yes"]);
    expect(within(item).queryByText(/"name"/)).not.toBeInTheDocument();

    await user.click(within(item).getByRole("button", { name: "Show JSON for Index email_1" }));
    const hide = within(item).getByRole("button", { name: "Hide JSON for Index email_1" });
    expect(hide).toHaveAttribute("aria-expanded", "true");
    expect(hide).toHaveTextContent("Hide JSON");
    expect(within(item).getByText(/"name": "email_1"/).textContent).toBe(
      '{\n  "fields": [\n    {\n      "direction": 1,\n      "fieldName": "email"\n    }\n  ],\n  "isUnique": true,\n  "name": "email_1"\n}',
    );

    hide.focus();
    await user.keyboard("{Enter}");
    expect(within(item).queryByText(/"name": "email_1"/)).not.toBeInTheDocument();
    expect(
      within(item).getByRole("button", { name: "Show JSON for Index email_1" }),
    ).toHaveAttribute("aria-expanded", "false");
  });

  it("orders readable lines by the label maps, then unknown properties, with Yes/No, not set and nested JSON (H8)", () => {
    renderRow(
      changed([
        {
          field: "field:note",
          label: "",
          kind: "added",
          mine: null,
          incoming:
            '{"zeta":7,"description":null,"isArray":false,"enumValues":["a"],"type":"String","name":"note","defaultValue":12345678901234567890}',
        },
        {
          field: "validation:email:Regex",
          label: "",
          kind: "added",
          mine: null,
          incoming: '{"value":"^a","isActive":true,"errorMessage":"starts with a"}',
        },
        {
          field: "policy:rls:p1:READ",
          label: "",
          kind: "removed",
          mine: '{"ruleGroup":{"rules":[]},"priority":2,"isAllowPolicy":false,"policyDescription":"d","fieldNames":["x"]}',
          incoming: null,
        },
        {
          field: "index:code_-1",
          label: "",
          kind: "added",
          mine: null,
          incoming:
            '{"fields":[{"direction":-1,"fieldName":"code"},{"direction":1,"fieldName":"at"}],"isUnique":false,"name":"code_-1"}',
        },
      ]),
      { expanded: true },
    );
    const linesOf = (group: string) =>
      within(screen.getByTestId(`import-review-group-${group}`))
        .getAllByRole("definition")
        .map((dd) => `${dd.previousElementSibling?.textContent} ${dd.textContent}`);

    expect(linesOf("fields")).toEqual([
      "type: String",
      "array: No",
      'enum values: [\n  "a"\n]',
      "description: not set",
      "default value: 12345678901234567890",
      "zeta: 7",
    ]);
    expect(
      within(screen.getByTestId("import-review-group-fields")).getByText("Incoming (file)"),
    ).toBeInTheDocument();
    expect(linesOf("validations")).toEqual([
      "value: ^a",
      "error message: starts with a",
      "active: Yes",
    ]);
    expect(linesOf("policies")).toEqual([
      "allow: No",
      "description: d",
      "priority: 2",
      'rules: {\n  "rules": []\n}',
      'field names: [\n  "x"\n]',
    ]);
    expect(linesOf("indexes")).toEqual(["fields: code (descending), at (ascending)", "unique: No"]);
  });

  it.each([
    ["a JSON array", '["a"]'],
    ["plain text", "^a$"],
  ])("shows %s added as plain text without Show JSON", (_, value) => {
    renderRow(
      changed([{ field: "field:x", label: "", kind: "added", mine: null, incoming: value }]),
      {
        expanded: true,
      },
    );
    const item = screen.getByTestId("import-review-change");
    expect(within(item).getByText(value)).toBeInTheDocument();
    expect(within(item).queryByRole("button")).not.toBeInTheDocument();
  });

  it("labels prototype-named and repeated properties with their raw names (H8)", () => {
    renderRow(
      changed([
        {
          field: "field:x",
          label: "",
          kind: "added",
          mine: null,
          incoming: '{"constructor":1,"toString":"a","type":"Int","type":"Float"}',
        },
      ]),
      { expanded: true },
    );
    const lines = screen
      .getAllByRole("definition")
      .map((dd) => `${dd.previousElementSibling?.textContent} ${dd.textContent}`);
    expect(lines).toEqual(["type: Int", "type: Float", "constructor: 1", "toString: a"]);
  });

  it("shows markup as literal text in readable lines, Show JSON and diffs (C18)", async () => {
    const user = userEvent.setup();
    renderRow(
      changed([
        {
          field: "field:x",
          label: "",
          kind: "added",
          mine: null,
          incoming: '{"description":"\\u003cscript\\u003ealert(1)\\u003c/script\\u003e"}',
        },
        {
          field: "schema:description",
          label: "",
          kind: "changed",
          mine: "<b>a</b>",
          incoming: "<script>x</script>\nline",
        },
      ]),
      { expanded: true },
    );
    expect(screen.getByText("<script>alert(1)</script>")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Show JSON for Field x" }));
    expect(screen.getByText(/"description": "<script>alert\(1\)<\/script>"/)).toBeInTheDocument();
    expect((await screen.findByTestId("diff-modified")).textContent).toBe(
      "<script>x</script>\nline",
    );
    expect(document.querySelector("script")).toBeNull();
  });
});
