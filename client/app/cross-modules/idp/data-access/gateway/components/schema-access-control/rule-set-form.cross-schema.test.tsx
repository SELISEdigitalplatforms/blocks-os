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

const EXISTS = /^Exists in/;
const NOT_EXISTS = /^Doesn't exist in/;

/** Opens a rule's operator menu and returns the group of the two lookup operators, below the divider. */
const openOperatorMenu = async (user: ReturnType<typeof userEvent.setup>, chipName: string) => {
  await user.click(screen.getByRole("button", { name: chipName }));
  const exists = await screen.findByRole("option", { name: EXISTS });
  return exists.closest<HTMLElement>("[cmdk-group]")!;
};

beforeEach(() => {
  vi.clearAllMocks();
});

describe("RuleSetForm: Another schema operators", () => {
  it("offers both lookup operators below a divider, after every other operator", async () => {
    const user = userEvent.setup();
    render(<RuleSetForm {...baseProps} seed={seedOf(row())} />);

    const group = await openOperatorMenu(user, "Set Operator");
    const lookups = within(group).getAllByRole("option");
    expect(lookups).toHaveLength(2);
    expect(lookups[0]).toHaveAccessibleName(EXISTS);
    expect(lookups[1]).toHaveAccessibleName(NOT_EXISTS);
    expect(lookups[0]).not.toHaveAttribute("aria-disabled", "true");
    expect(lookups[1]).not.toHaveAttribute("aria-disabled", "true");
    expect(lookups[0]).toHaveTextContent("The value is found in a field of another schema.");
    expect(lookups[1]).toHaveTextContent("The value isn't found in a field of another schema.");
    expect(group.previousElementSibling).toHaveAttribute("cmdk-separator");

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
      <RuleSetForm {...baseProps} editingPolicy={policyOf([regionEqualsStatic], false)} />,
    );

    const group = await openOperatorMenu(user, "Equal");
    for (const option of within(group).getAllByRole("option")) {
      expect(option).toHaveAttribute("aria-disabled", "true");
      expect(option).toHaveTextContent("Only available in rule sets that allow access");
    }
  });

  it("offers them on these system schemas with no setting", async () => {
    const user = userEvent.setup();
    render(<RuleSetForm {...baseProps} seed={seedOf(row())} />);
    const group = await openOperatorMenu(user, "Set Operator");
    for (const option of within(group).getAllByRole("option")) {
      expect(option).not.toHaveAttribute("aria-disabled", "true");
      expect(option).not.toHaveTextContent("platform update");
    }
  });

  it("saves reference in the payload with operator 15", async () => {
    const user = userEvent.setup({ pointerEventsCheck: 0 });
    render(
      <RuleSetForm
        {...baseProps}
       
        seed={seedOf(row({ operator: "EQUAL", compareSource: "static-value", compareValue: "eu" }))}
      />,
    );

    const group = await openOperatorMenu(user, "Equal");
    await user.click(within(group).getByRole("option", { name: EXISTS }));

    expect(screen.queryByRole("button", { name: "eu" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Static Value" })).not.toBeInTheDocument();
    const expression = screen.getByLabelText(/expression/);
    expect(within(expression).getByRole("button", { name: "Exists in" })).toBeInTheDocument();
    await user.click(within(expression).getByRole("combobox", { name: "Target schema" }));
    // A system schema's policy looks only into the platform's User and Role, and says so.
    const listbox = await screen.findByRole("listbox");
    expect(within(listbox).getAllByRole("option").map((o) => o.textContent)).toEqual(["Usersystem", "Rolesystem"]);
    expect(screen.getByText("Rules on system schemas look only into system schemas.")).toBeInTheDocument();
    await user.click(await screen.findByRole("option", { name: /^User/ }));
    expect(within(expression).getByRole("combobox", { name: "Target field: ItemId" })).toBeInTheDocument();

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

  it("explains each lookup under its row: one sentence, and a limits line whose How it works opens the note", async () => {
    const user = userEvent.setup();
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
      <RuleSetForm {...baseProps} editingPolicy={policyOf([regionEqualsStatic, lookup, { ...lookup, operator: 16 }])} />,
    );

    expect(
      screen.getByText("Allows Order rows whose Region is the UserName of a User where Email is the current user's Email."),
    ).toBeInTheDocument();
    expect(
      screen.getByText("Allows Order rows whose Region isn't the UserName of any User where Email is the current user's Email."),
    ).toBeInTheDocument();
    expect(screen.getAllByText("One lookup per request, up to 5,000 matches. Index User on Email, UserName.")).toHaveLength(2);
    expect(screen.queryByRole("note")).not.toBeInTheDocument();
    await user.click(screen.getAllByRole("button", { name: "How it works" })[0]);
    expect(screen.getByRole("note")).toHaveTextContent("add an index on User over Email, UserName.");
    expect(screen.getAllByRole("combobox", { name: "Target schema: User" })).toHaveLength(2);
  });

  it("renders existing rules exactly as before", () => {
    const existing = policyOf([
      regionEqualsStatic,
      { leftSource: 1, leftOperand: "Region", operator: 12, rightSource: 2, rightOperand: "", staticValue: null },
      { leftSource: 0, leftOperand: "roles", operator: 8, rightSource: 0, rightOperand: "email", staticValue: null },
      { leftSource: 1, leftOperand: "Region", operator: 10, rightSource: 2, rightOperand: "", staticValue: "pre" },
      { leftSource: 1, leftOperand: "Level", operator: 2, rightSource: 2, rightOperand: "", staticValue: "3" },
    ]);
    const { container } = render(<RuleSetForm {...baseProps} editingPolicy={existing} />);

    expect(screen.queryByRole("note")).not.toBeInTheDocument();
    // React's generated ids depend on what rendered before; the markup around them must not change.
    expect(container.innerHTML.replace(/_r_[0-9a-z]+_/g, "_r_")).toMatchSnapshot();
  });
});
