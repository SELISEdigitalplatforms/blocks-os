import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { mockProjectStoreFactory } from "@/test-utils/__mocks__";
import type { PolicyReferenceTargetSchema } from "@/components/policy-reference/policy-reference.model";
import type { RuleRowValues } from "@blocks-idp/data-access/gateway/utils/schema-access-control.utils";

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= vi.fn(() => false) as never;
  Element.prototype.setPointerCapture ??= vi.fn() as never;
  Element.prototype.releasePointerCapture ??= vi.fn() as never;
  Element.prototype.scrollIntoView ??= vi.fn() as never;
});

const onStage = vi.fn();

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  ...mockProjectStoreFactory(),
}));

import { RuleSetForm } from "./rule-set-form";

/** Platform schemas are system schemas, so only the verified system entities can be looked into. */
const REFERENCE_SCHEMAS: PolicyReferenceTargetSchema[] = [
  {
    schemaName: "User",
    isSystemEntity: true,
    fields: [
      { name: "UserId", type: "String", isArray: false },
      { name: "DepartmentId", type: "String", isArray: false },
    ],
  },
];

const baseProps = {
  schemaFields: [
    { name: "title", type: "String" },
    { name: "count", type: "Int" },
  ],
  schemaName: "Order",
  schemaId: "order-id",
  operation: 0,
  fieldNames: [],
  level: "row" as const,
  onStage,
  referenceSchemas: REFERENCE_SCHEMAS,
};

const TARGET = { schemaName: "User", fieldName: "DepartmentId" };
const LOCKED = "This rule can't be changed until the platform update is complete. You can remove it.";

const row = (overrides: Partial<RuleRowValues> = {}): RuleRowValues => ({
  source: "schema-field",
  field: "title",
  operator: "EXISTS_IN",
  compareSource: "",
  compareValue: "",
  reference: TARGET,
  ...overrides,
});

const seedOf = (...rules: RuleRowValues[]) => ({ name: "Lookup set", logicalOperator: "AND" as const, rules });

type EditingPolicy = Parameters<typeof RuleSetForm>[0]["editingPolicy"];
const policyOf = (rules: unknown[]) =>
  ({
    itemId: "policy-1",
    policyName: "Stored set",
    policyDescription: "desc",
    fieldNames: [],
    priority: 1,
    isAllowPolicy: true,
    ruleGroup: { logicalOperator: 0, rules, nestedGroups: [] },
  }) as unknown as EditingPolicy;

const storedLookup = {
  leftSource: 1,
  leftOperand: "title",
  operator: 15,
  rightSource: 2,
  rightOperand: "",
  rightOperands: [],
  staticValue: null,
  reference: TARGET,
};
const titleEqualsStatic = { leftSource: 1, leftOperand: "title", operator: 0, rightSource: 2, rightOperand: "", rightOperands: [], staticValue: "abc" };

const saveButton = () => screen.getByRole("button", { name: "Save rule set" });

const savedRules = async (user: ReturnType<typeof userEvent.setup>) => {
  await waitFor(() => expect(saveButton()).toBeEnabled());
  await user.click(saveButton());
  await waitFor(() => expect(onStage).toHaveBeenCalledTimes(1));
  return onStage.mock.calls[0][0].payload.ruleGroup.rules;
};

beforeEach(() => {
  vi.clearAllMocks();
});

describe("RuleSetForm: stored and switched Another schema rules", () => {
  it("drops the reference when a lookup is switched back to another operator", async () => {
    const user = userEvent.setup({ pointerEventsCheck: 0 });
    render(<RuleSetForm {...baseProps} crossSchemaAccessLevel="AllSchemas" seed={seedOf(row())} />);

    await user.click(screen.getByRole("button", { name: "Exists in another schema" }));
    await user.click(await screen.findByRole("option", { name: /^Equal$/ }));
    expect(screen.queryByRole("combobox", { name: "Target schema" })).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Set Right operand" }));
    await user.click(await screen.findByRole("option", { name: "Static Value" }));
    await user.type(await screen.findByPlaceholderText("Enter value"), "abc");
    await user.tab();

    const [rule] = await savedRules(user);
    expect(rule).toMatchObject({ operator: 0, rightSource: 2, staticValue: "abc" });
    expect(rule).not.toHaveProperty("reference");
  });

  it("sends a clean right side for a lookup row that still holds a stale compare value", async () => {
    const user = userEvent.setup({ pointerEventsCheck: 0 });
    render(
      <RuleSetForm
        {...baseProps}
        crossSchemaAccessLevel="AllSchemas"
        seed={seedOf(row({ compareSource: "auth", compareValue: "userId" }))}
      />,
    );

    const [rule] = await savedRules(user);
    expect(rule).toEqual({
      leftSource: 1,
      leftOperand: "title",
      operator: 15,
      rightSource: 2,
      rightOperand: "",
      rightOperands: [],
      staticValue: null,
      reference: TARGET,
    });
  });

  it("shows a stored lookup the level doesn't allow read-only, and blocks Save until it is removed", async () => {
    const user = userEvent.setup({ pointerEventsCheck: 0 });
    render(<RuleSetForm {...baseProps} editingPolicy={policyOf([titleEqualsStatic, storedLookup])} />);

    expect(screen.getByText(LOCKED)).toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: "Target schema" })).toBeDisabled();
    await waitFor(() => expect(saveButton()).toBeDisabled());
    expect(screen.getByText("Can't be saved until the platform update is complete. Remove the rule that looks into another schema.")).toBeInTheDocument();

    await user.click(screen.getAllByRole("button", { name: "Remove rule" })[1]);
    expect(screen.queryByText(LOCKED)).not.toBeInTheDocument();
    await waitFor(() => expect(saveButton()).toBeEnabled());
  });

  it("says a field must be picked when the target has none that matches", async () => {
    const user = userEvent.setup({ pointerEventsCheck: 0 });
    render(
      <RuleSetForm
        {...baseProps}
        crossSchemaAccessLevel="AllSchemas"
        seed={seedOf(row({ field: "count", reference: undefined }))}
      />,
    );

    // User has no number field, so no field is picked for the Int property.
    await user.click(screen.getByRole("combobox", { name: "Target schema" }));
    await user.click(await screen.findByRole("option", { name: /^User/ }));

    const card = screen.getByText("Condition 1").closest("div") as HTMLElement;
    expect(await within(card).findByText("Pick the field to match")).toBeInTheDocument();
    await waitFor(() => expect(saveButton()).toBeDisabled());
  });
});
