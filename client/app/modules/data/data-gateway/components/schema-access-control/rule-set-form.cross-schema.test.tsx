import { render as rtlRender, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactElement } from "react";
import userEvent from "@testing-library/user-event";
import { beforeAll, beforeEach, describe, expect, it, vi } from "vitest";

import type { PolicyReferenceTargetSchema } from "@/components/policy-reference/policy-reference.model";
import type { RuleRowValues } from "@/modules/data/data-gateway/utils/schema-access-control.utils";

// Radix Select / Popover rely on pointer-capture and scrollIntoView APIs jsdom lacks.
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
  { schemaName: "User", isSystemEntity: true, fields: [{ name: "Email", type: "String", isArray: false }] },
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

const row = (overrides: Partial<RuleRowValues> = {}): RuleRowValues => ({
  source: "schema-field",
  field: "title",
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

const titleEqualsStatic = {
  leftSource: 1,
  leftOperand: "title",
  operator: 0,
  rightSource: 2,
  rightOperand: "",
  rightOperands: [],
  staticValue: "abc",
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
    render(<RuleSetForm {...baseProps} crossSchemaAccessLevel="TenantSchemas" seed={seedOf(row())} />);

    const group = await openOperatorMenu(user, "Set Operator");
    const lookups = within(group).getAllByRole("option");
    expect(lookups).toHaveLength(2);
    expect(lookups[0]).toHaveAccessibleName(EXISTS);
    expect(lookups[1]).toHaveAccessibleName(NOT_EXISTS);
    expect(lookups[0]).not.toHaveAttribute("aria-disabled", "true");
    expect(lookups[1]).not.toHaveAttribute("aria-disabled", "true");
    // Each says what it does in one line.
    expect(lookups[0]).toHaveTextContent("Matches when the value is found in a field of another schema.");
    expect(lookups[1]).toHaveTextContent("Matches when the value isn't found in a field of another schema.");

    // They come after every existing operator, which keep their order.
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
      <RuleSetForm {...baseProps} crossSchemaAccessLevel="AllSchemas" editingPolicy={policyOf([titleEqualsStatic], false)} />,
    );

    const group = await openOperatorMenu(user, "Equal");
    for (const option of within(group).getAllByRole("option")) {
      expect(option).toHaveAttribute("aria-disabled", "true");
      expect(option).toHaveTextContent("Only available in rule sets that allow access");
    }
  });

  it("disables them when crossSchemaAccessRules doesn't allow this schema", async () => {
    const user = userEvent.setup();
    // Off (the default when the server sends nothing).
    const off = render(<RuleSetForm {...baseProps} seed={seedOf(row())} />);
    let group = await openOperatorMenu(user, "Set Operator");
    for (const option of within(group).getAllByRole("option")) {
      expect(option).toHaveAttribute("aria-disabled", "true");
      expect(option).toHaveTextContent("Available after the platform update");
    }
    off.unmount();

    // TenantSchemas does not yet cover a system schema's policy.
    render(<RuleSetForm {...baseProps} crossSchemaAccessLevel="TenantSchemas" isSystemSchema seed={seedOf(row())} />);
    group = await openOperatorMenu(user, "Set Operator");
    for (const option of within(group).getAllByRole("option")) {
      expect(option).toHaveAttribute("aria-disabled", "true");
      expect(option).toHaveTextContent("Available after the platform update");
    }
  });

  it("saves reference in the payload with operator 15", async () => {
    const user = userEvent.setup({ pointerEventsCheck: 0 });
    render(
      <RuleSetForm
        {...baseProps}
        crossSchemaAccessLevel="TenantSchemas"
        seed={seedOf(row({ operator: "EQUAL", compareSource: "static-value", compareValue: "abc" }))}
      />,
    );

    const group = await openOperatorMenu(user, "Equal");
    await user.click(within(group).getByRole("option", { name: EXISTS }));

    // The compare-with / value chips give way to the lookup.
    expect(screen.queryByRole("button", { name: "abc" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Static Value" })).not.toBeInTheDocument();
    await user.click(screen.getByRole("combobox", { name: "Target schema" }));
    await user.click(await screen.findByRole("option", { name: "Employee" }));

    const save = screen.getByRole("button", { name: "Save rule set" });
    await waitFor(() => expect(save).toBeEnabled());
    await user.click(save);

    await waitFor(() => expect(onStage).toHaveBeenCalledTimes(1));
    const [rule] = onStage.mock.calls[0][0].payload.ruleGroup.rules;
    // The right side is cleared the way an Is Null rule sends it.
    expect(rule).toEqual({
      leftSource: 1,
      leftOperand: "title",
      operator: 15,
      rightSource: 2,
      rightOperand: "",
      rightOperands: [],
      staticValue: null,
      reference: { schemaName: "Employee", fieldName: "ItemId" },
    });
  });

  it("shows the note when any rule uses the operators", () => {
    const lookup = {
      leftSource: 1,
      leftOperand: "title",
      operator: 16,
      rightSource: 2,
      rightOperand: "",
      rightOperands: [],
      staticValue: null,
      reference: {
        schemaName: "Employee",
        fieldName: "DepartmentId",
        filter: {
          logicalOperator: 0,
          rules: [{ leftSource: 1, leftOperand: "UserId", operator: 0, rightSource: 0, rightOperand: "userId", rightOperands: [], staticValue: null }],
          nestedGroups: [],
        },
      },
    };
    render(
      <RuleSetForm {...baseProps} crossSchemaAccessLevel="TenantSchemas" editingPolicy={policyOf([titleEqualsStatic, lookup, { ...lookup, operator: 15 }])} />,
    );

    const notes = screen.getAllByRole("note");
    expect(notes).toHaveLength(1);
    expect(notes[0]).toHaveTextContent("This rule looks up Employee once per request.");
    expect(notes[0]).toHaveTextContent("add an index on Employee over UserId, DepartmentId.");
    // The stored lookup shows in its row.
    expect(screen.getAllByRole("combobox", { name: "Target schema" })[0]).toHaveTextContent("Employee");
  });

  it("renders existing rules exactly as before", () => {
    const existing = policyOf([
      titleEqualsStatic,
      { leftSource: 1, leftOperand: "title", operator: 12, rightSource: 2, rightOperand: "", staticValue: null },
      { leftSource: 0, leftOperand: "roles", operator: 8, rightSource: 0, rightOperand: "email", staticValue: null },
      { leftSource: 1, leftOperand: "title", operator: 10, rightSource: 2, rightOperand: "", staticValue: "pre" },
      { leftSource: 1, leftOperand: "count", operator: 2, rightSource: 2, rightOperand: "", staticValue: "3" },
    ]);
    const { container } = render(<RuleSetForm {...baseProps} crossSchemaAccessLevel="AllSchemas" editingPolicy={existing} />);

    expect(screen.queryByRole("note")).not.toBeInTheDocument();
    // React's generated ids depend on what rendered before; the markup around them must not change.
    expect(container.innerHTML.replace(/_r_[0-9a-z]+_/g, "_r_")).toMatchSnapshot();
  });
});
