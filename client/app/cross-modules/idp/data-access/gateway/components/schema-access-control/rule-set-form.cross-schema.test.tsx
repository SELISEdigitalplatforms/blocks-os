import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { mockProjectStoreFactory } from "@/test-utils/__mocks__";
import type { PolicyReferenceTargetSchema } from "@/components/policy-reference/policy-reference.model";
import type { RuleRowValues } from "@blocks-idp/data-access/gateway/utils/schema-access-control.utils";

// Radix Select / Popover rely on pointer-capture and scrollIntoView APIs jsdom lacks.
beforeAll(() => {
  Element.prototype.hasPointerCapture ??= vi.fn(() => false) as never;
  Element.prototype.setPointerCapture ??= vi.fn() as never;
  Element.prototype.releasePointerCapture ??= vi.fn() as never;
  Element.prototype.scrollIntoView ??= vi.fn() as never;
});

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  ...mockProjectStoreFactory(),
}));

import { RuleSetForm } from "./rule-set-form";

const onStage = vi.fn();

/** Platform schemas are system schemas, so only the verified system entities can be looked into. */
const REFERENCE_SCHEMAS: PolicyReferenceTargetSchema[] = [
  {
    schemaName: "User",
    isSystemEntity: true,
    fields: [
      { name: "UserName", type: "String", isArray: false },
      { name: "Email", type: "String", isArray: false },
    ],
  },
  { schemaName: "Role", isSystemEntity: true, fields: [{ name: "Slug", type: "String", isArray: false }] },
];

const baseProps = {
  schemaFields: [
    { name: "Region", type: "String" },
    { name: "Level", type: "Int" },
  ],
  schemaName: "Order",
  schemaId: "order-id",
  operation: 0,
  fieldNames: [],
  level: "row" as const,
  onStage,
  referenceSchemas: REFERENCE_SCHEMAS,
};

const row = (overrides: Partial<RuleRowValues> = {}): RuleRowValues => ({
  source: "schema-field",
  field: "Region",
  operator: "",
  compareSource: "",
  compareValue: "",
  ...overrides,
});

const seedOf = (rule: RuleRowValues) => ({ name: "Lookup set", logicalOperator: "AND" as const, rules: [rule] });

type EditingPolicy = Parameters<typeof RuleSetForm>[0]["editingPolicy"];

const policyOf = (rules: unknown[], isAllowPolicy = true) =>
  ({
    itemId: "policy-1",
    policyName: "Stored set",
    policyDescription: "desc",
    fieldNames: [],
    priority: 1,
    isAllowPolicy,
    ruleGroup: { logicalOperator: 0, rules, nestedGroups: [] },
  }) as unknown as EditingPolicy;

const regionEqualsStatic = {
  leftSource: 1,
  leftOperand: "Region",
  operator: 0,
  rightSource: 2,
  rightOperand: "",
  rightOperands: [],
  staticValue: "eu",
};

const EXISTS = /^Exists in another schema/;
const NOT_EXISTS = /^Doesn't exist in another schema/;

const openOperatorMenu = async (user: ReturnType<typeof userEvent.setup>, chipName: string) => {
  await user.click(screen.getByRole("button", { name: chipName }));
  return screen.findByRole("group", { name: "Another schema" });
};

beforeEach(() => {
  vi.clearAllMocks();
});

describe("RuleSetForm: Another schema operators", () => {
  it("offers an Another schema group with both operators", async () => {
    const user = userEvent.setup();
    render(<RuleSetForm {...baseProps} crossSchemaAccessLevel="AllSchemas" seed={seedOf(row())} />);

    const group = await openOperatorMenu(user, "Set Operator");
    const lookups = within(group).getAllByRole("option");
    expect(lookups).toHaveLength(2);
    expect(lookups[0]).toHaveAccessibleName(EXISTS);
    expect(lookups[1]).toHaveAccessibleName(NOT_EXISTS);
    expect(lookups[0]).not.toHaveAttribute("aria-disabled", "true");
    expect(lookups[1]).not.toHaveAttribute("aria-disabled", "true");
    expect(lookups[0]).toHaveTextContent("Matches when the value is found in a field of another schema.");
    expect(lookups[1]).toHaveTextContent("Matches when the value isn't found in a field of another schema.");

    const all = screen.getAllByRole("option");
    expect(all.slice(-2)).toEqual(lookups);
    expect(all.slice(0, -2).map((option) => option.textContent)).toEqual([
      "Equal",
      "Not Equal",
      "In",
      "Not In",
      "Start With",
      "End With",
      "Is Null",
      "Is Not Null",
    ]);
  });

  it("disables them in a deny rule set with 'Only available in rule sets that allow access'", async () => {
    const user = userEvent.setup();
    render(
      <RuleSetForm {...baseProps} crossSchemaAccessLevel="AllSchemas" editingPolicy={policyOf([regionEqualsStatic], false)} />,
    );

    const group = await openOperatorMenu(user, "Equal");
    for (const option of within(group).getAllByRole("option")) {
      expect(option).toHaveAttribute("aria-disabled", "true");
      expect(option).toHaveTextContent("Only available in rule sets that allow access");
    }
  });

  it("disables them when crossSchemaAccessRules doesn't allow this schema", async () => {
    const user = userEvent.setup();
    // Off (the default when the server sends nothing), and TenantSchemas: platform schemas need AllSchemas.
    for (const level of [undefined, "TenantSchemas" as const]) {
      const view = render(<RuleSetForm {...baseProps} crossSchemaAccessLevel={level} seed={seedOf(row())} />);
      const group = await openOperatorMenu(user, "Set Operator");
      for (const option of within(group).getAllByRole("option")) {
        expect(option).toHaveAttribute("aria-disabled", "true");
        expect(option).toHaveTextContent("Available after the platform update");
      }
      view.unmount();
    }
  });

  it("saves reference in the payload with operator 15", async () => {
    const user = userEvent.setup({ pointerEventsCheck: 0 });
    render(
      <RuleSetForm
        {...baseProps}
        crossSchemaAccessLevel="AllSchemas"
        seed={seedOf(row({ operator: "EQUAL", compareSource: "static-value", compareValue: "eu" }))}
      />,
    );

    const group = await openOperatorMenu(user, "Equal");
    await user.click(within(group).getByRole("option", { name: EXISTS }));

    expect(screen.queryByRole("button", { name: "eu" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Static Value" })).not.toBeInTheDocument();
    await user.click(screen.getByRole("combobox", { name: "Target schema" }));
    await user.click(await screen.findByRole("option", { name: /^User/ }));

    const save = screen.getByRole("button", { name: "Save rule set" });
    await waitFor(() => expect(save).toBeEnabled());
    await user.click(save);

    await waitFor(() => expect(onStage).toHaveBeenCalledTimes(1));
    const [rule] = onStage.mock.calls[0][0].payload.ruleGroup.rules;
    expect(rule).toEqual({
      leftSource: 1,
      leftOperand: "Region",
      operator: 15,
      rightSource: 2,
      rightOperand: "",
      rightOperands: [],
      staticValue: null,
      reference: { schemaName: "User", fieldName: "ItemId" },
    });
  });

  it("shows the note when any rule uses the operators", () => {
    const lookup = {
      leftSource: 1,
      leftOperand: "Region",
      operator: 15,
      rightSource: 2,
      rightOperand: "",
      rightOperands: [],
      staticValue: null,
      reference: {
        schemaName: "User",
        fieldName: "UserName",
        filter: {
          logicalOperator: 0,
          rules: [{ leftSource: 1, leftOperand: "Email", operator: 0, rightSource: 0, rightOperand: "email", rightOperands: [], staticValue: null }],
          nestedGroups: [],
        },
      },
    };
    render(
      <RuleSetForm {...baseProps} crossSchemaAccessLevel="AllSchemas" editingPolicy={policyOf([regionEqualsStatic, lookup, { ...lookup, operator: 16 }])} />,
    );

    const notes = screen.getAllByRole("note");
    expect(notes).toHaveLength(1);
    expect(notes[0]).toHaveTextContent("This rule looks up User once per request.");
    expect(notes[0]).toHaveTextContent("add an index on User over Email, UserName.");
    expect(screen.getAllByRole("combobox", { name: "Target schema" })[0]).toHaveTextContent("User");
  });

  it("renders existing rules exactly as before", () => {
    const existing = policyOf([
      regionEqualsStatic,
      { leftSource: 1, leftOperand: "Region", operator: 12, rightSource: 2, rightOperand: "", staticValue: null },
      { leftSource: 0, leftOperand: "roles", operator: 8, rightSource: 0, rightOperand: "email", staticValue: null },
      { leftSource: 1, leftOperand: "Region", operator: 10, rightSource: 2, rightOperand: "", staticValue: "pre" },
      { leftSource: 1, leftOperand: "Level", operator: 2, rightSource: 2, rightOperand: "", staticValue: "3" },
    ]);
    const { container } = render(<RuleSetForm {...baseProps} crossSchemaAccessLevel="AllSchemas" editingPolicy={existing} />);

    expect(screen.queryByRole("note")).not.toBeInTheDocument();
    // React's generated ids depend on what rendered before; the markup around them must not change.
    expect(container.innerHTML.replace(/_r_[0-9a-z]+_/g, "_r_")).toMatchSnapshot();
  });
});
