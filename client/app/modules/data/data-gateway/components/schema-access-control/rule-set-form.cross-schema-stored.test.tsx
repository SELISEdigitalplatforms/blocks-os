import { render as rtlRender, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactElement } from "react";
import userEvent from "@testing-library/user-event";
import { beforeAll, beforeEach, describe, expect, it, vi } from "vitest";

import type { PolicyReferenceTargetSchema } from "@/components/policy-reference/policy-reference.model";
import type { RuleRowValues } from "@/modules/data/data-gateway/utils/schema-access-control.utils";

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= vi.fn(() => false) as never;
  Element.prototype.setPointerCapture ??= vi.fn() as never;
  Element.prototype.releasePointerCapture ??= vi.fn() as never;
  Element.prototype.scrollIntoView ??= vi.fn() as never;
});

const onStage = vi.fn();

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
  HttpClient: class {},
}));
vi.mock("@blocks-idp/iam/services/role.service", () => ({
  roleService: { getRoles: vi.fn(async () => ({ data: [], totalCount: 0, errors: null })) },
}));
vi.mock("@blocks-idp/iam/services/user.service", () => ({
  userService: {
    getUsers: vi.fn(async () => ({ data: [], totalCount: 0, errors: null })),
    getUserById: vi.fn(async () => ({ data: undefined, errors: null })),
  },
}));

import { RuleSetForm } from "@/modules/data/data-gateway/components/schema-access-control/rule-set-form";

const render = (ui: ReactElement) =>
  rtlRender(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 } } })}>
      {ui}
    </QueryClientProvider>,
  );

const REFERENCE_SCHEMAS: PolicyReferenceTargetSchema[] = [
  {
    schemaName: "Employee",
    isSystemEntity: false,
    fields: [
      { name: "UserId", type: "String", isArray: false },
      { name: "DepartmentId", type: "String", isArray: false },
    ],
  },
];

const baseProps = {
  schemaFields: [
    { name: "title", type: "String", isArray: false },
    { name: "count", type: "Int", isArray: false },
  ],
  schemaName: "Products",
  schemaId: "schema-1",
  operation: 0,
  fieldNames: [],
  level: "row" as const,
  onStage,
  referenceSchemas: REFERENCE_SCHEMAS,
};

const EMPLOYEE = { schemaName: "Employee", fieldName: "DepartmentId" };
const LOCKED = "This rule can't be changed until the platform update is complete. You can remove it.";

const row = (overrides: Partial<RuleRowValues> = {}): RuleRowValues => ({
  source: "schema-field",
  field: "title",
  operator: "EXISTS_IN",
  compareSource: "",
  compareValue: "",
  reference: EMPLOYEE,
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
  reference: EMPLOYEE,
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
    render(<RuleSetForm {...baseProps} crossSchemaAccessLevel="TenantSchemas" seed={seedOf(row())} />);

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
        crossSchemaAccessLevel="TenantSchemas"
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
      reference: EMPLOYEE,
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
        crossSchemaAccessLevel="TenantSchemas"
        seed={seedOf(row({ field: "count", reference: undefined }))}
      />,
    );

    // Employee has no number field, so no field is picked for the Int property.
    await user.click(screen.getByRole("combobox", { name: "Target schema" }));
    await user.click(await screen.findByRole("option", { name: "Employee" }));

    const card = screen.getByText("Condition 1").closest("div") as HTMLElement;
    expect(await within(card).findByText("Pick the field to match")).toBeInTheDocument();
    await waitFor(() => expect(saveButton()).toBeDisabled());
  });

  it("says a field must be picked for a stored lookup saved without one", async () => {
    // The form checks a stored set when it opens.
    render(
      <RuleSetForm
        {...baseProps}
        crossSchemaAccessLevel="TenantSchemas"
        editingPolicy={policyOf([{ ...storedLookup, reference: { schemaName: "Employee" } }])}
      />,
    );

    expect(await screen.findByText("Pick the field to match")).toBeInTheDocument();
    await waitFor(() => expect(saveButton()).toBeDisabled());
  });
});
