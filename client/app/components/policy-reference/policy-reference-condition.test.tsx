import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it, vi } from "vitest";

import { PolicyReferenceCondition } from "@/components/policy-reference/policy-reference-condition";
import { PolicyReferenceNote } from "@/components/policy-reference/policy-reference-note";
import type { PolicyReference, PolicyReferenceTargetSchema } from "@/components/policy-reference/policy-reference.model";
import { formRowToPolicyRule as idpFormRowToPolicyRule } from "@/cross-modules/idp/data-access/gateway/utils/schema-access-control.utils";
import { formRowToPolicyRule as gatewayFormRowToPolicyRule } from "@/modules/data/data-gateway/utils/schema-access-control.utils";

const field = (name: string, type: string, isArray = false) => ({ name, type, isArray });

const SCHEMAS: PolicyReferenceTargetSchema[] = [
  {
    schemaName: "Employee",
    description: "People on the payroll",
    isSystemEntity: false,
    fields: [
      field("UserId", "String"),
      field("DepartmentId", "String"),
      field("Age", "Int"),
      field("Salary", "Float"),
      field("Tags", "String", true),
      field("Active", "Boolean"),
    ],
  },
  { schemaName: "Department", isSystemEntity: false, fields: [field("Code", "String")] },
  { schemaName: "User", isSystemEntity: true, fields: [field("Email", "String")] },
  { schemaName: "Role", isSystemEntity: true, fields: [field("Slug", "String")] },
  // A system entity open to rules whose collection isn't verified: never offered.
  { schemaName: "AuditLog", isSystemEntity: true, fields: [field("Actor", "String")] },
];

const MY_DEPARTMENT: PolicyReference = {
  schemaName: "Employee",
  fieldName: "DepartmentId",
  filter: {
    logicalOperator: 0,
    rules: [
      { leftSource: 1, leftOperand: "UserId", operator: 0, rightSource: 0, rightOperand: "userId", rightOperands: [], staticValue: null },
    ],
    nestedGroups: [],
  },
};

function Harness({
  initial,
  leftFieldType = "String",
  isSystemPolicy = false,
  schemas = SCHEMAS,
  onChange,
}: Readonly<{
  initial?: PolicyReference;
  leftFieldType?: string;
  isSystemPolicy?: boolean;
  schemas?: PolicyReferenceTargetSchema[];
  onChange?: (reference: PolicyReference) => void;
}>) {
  const [value, setValue] = useState<PolicyReference | undefined>(initial);
  return (
    <PolicyReferenceCondition
      value={value}
      leftFieldType={leftFieldType}
      schemas={schemas}
      isSystemPolicy={isSystemPolicy}
      onChange={(next) => {
        setValue(next);
        onChange?.(next);
      }}
    />
  );
}

const openTargets = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(screen.getByRole("combobox", { name: "Target schema" }));
  return screen.getByRole("listbox");
};

describe("PolicyReferenceCondition", () => {
  it("offers Entities plus the verified system entities, User and Role", async () => {
    const user = userEvent.setup();
    render(<Harness />);
    const list = await openTargets(user);
    const names = within(list).getAllByRole("option").map((o) => o.textContent);
    expect(names.some((n) => n?.startsWith("Employee"))).toBe(true);
    expect(names.some((n) => n?.startsWith("Department"))).toBe(true);
    expect(names.some((n) => n?.startsWith("User"))).toBe(true);
    expect(names.some((n) => n?.startsWith("Role"))).toBe(true);
    expect(names.some((n) => n?.startsWith("AuditLog"))).toBe(false);
  });

  it("offers only system entities on a system schema's policy", async () => {
    const user = userEvent.setup();
    render(<Harness isSystemPolicy />);
    const list = await openTargets(user);
    const names = within(list).getAllByRole("option").map((o) => o.textContent ?? "");
    expect(names).toHaveLength(2);
    expect(names[0]).toMatch(/^User/);
    expect(names[1]).toMatch(/^Role/);
  });

  it("picking a target picks its first type-compatible field", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<Harness leftFieldType="Int" onChange={onChange} />);
    await openTargets(user);
    await user.click(screen.getByRole("option", { name: /^Employee/ }));
    expect(onChange).toHaveBeenLastCalledWith({ schemaName: "Employee", fieldName: "Age" });
  });

  it("only type-compatible single-value fields of the target can be picked", async () => {
    const user = userEvent.setup();
    render(<Harness leftFieldType="Int" initial={{ schemaName: "Employee", fieldName: "Age" }} />);
    await user.click(screen.getByRole("combobox", { name: "Target field" }));
    const list = screen.getByRole("listbox");
    const option = (name: string) => within(list).getByRole("option", { name });
    expect(option("Age")).not.toHaveAttribute("aria-disabled", "true");
    expect(option("Salary")).not.toHaveAttribute("aria-disabled", "true");
    for (const name of ["ItemId", "UserId", "DepartmentId", "Tags", "Active"]) {
      expect(option(name)).toHaveAttribute("aria-disabled", "true");
    }
  });

  it("ItemId is a text field", async () => {
    const user = userEvent.setup();
    render(<Harness initial={{ schemaName: "Employee", fieldName: "ItemId" }} />);
    await user.click(screen.getByRole("combobox", { name: "Target field" }));
    const list = screen.getByRole("listbox");
    expect(within(list).getByRole("option", { name: "ItemId" })).not.toHaveAttribute("aria-disabled", "true");
    expect(within(list).getByRole("option", { name: "Age" })).toHaveAttribute("aria-disabled", "true");
  });

  it("a WHERE condition compares with a fixed value or a current-user value only", async () => {
    const user = userEvent.setup();
    render(<Harness initial={MY_DEPARTMENT} />);
    const where = screen.getByRole("group", { name: "Where" });
    const compareWith = within(where).getByRole("group", { name: "Compare with" });
    expect(within(compareWith).getAllByRole("button").map((b) => b.textContent)).toEqual(["Fixed value", "Current user"]);
    const chips = within(where).getByRole("group", { name: "Current user value" });
    expect(within(chips).getAllByRole("button").map((b) => b.textContent)).toEqual([
      "UserId",
      "Email",
      "Roles",
      "Permissions",
      "OrganizationId",
      "TenantId",
    ]);
    expect(within(chips).getByRole("button", { name: "UserId" })).toHaveAttribute("aria-pressed", "true");

    await user.click(within(compareWith).getByRole("button", { name: "Fixed value" }));
    expect(within(where).getByRole("textbox", { name: "Value" })).toBeInTheDocument();
    expect(within(where).queryByRole("group", { name: "Current user value" })).not.toBeInTheDocument();
  });

  it("a WHERE condition's left side is a field of the target, and offers no lookups", async () => {
    const user = userEvent.setup();
    render(<Harness initial={MY_DEPARTMENT} />);
    const where = screen.getByRole("group", { name: "Where" });
    await user.click(within(where).getByRole("combobox", { name: "Where field" }));
    const fields = within(screen.getByRole("listbox")).getAllByRole("option").map((o) => o.textContent);
    expect(fields).toEqual(["ItemId", "UserId", "DepartmentId", "Age", "Salary", "Tags", "Active"]);
    await user.keyboard("{Escape}");

    await user.click(within(where).getByRole("combobox", { name: "Where operator" }));
    const operators = within(screen.getByRole("listbox")).getAllByRole("option").map((o) => o.textContent ?? "");
    expect(operators.length).toBeGreaterThan(0);
    expect(operators.some((o) => /another schema/i.test(o))).toBe(false);
  });

  it("a list field compares with the current user by includes / doesn't include", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const tagsIncludesUser: PolicyReference = {
      schemaName: "Employee",
      fieldName: "DepartmentId",
      filter: {
        logicalOperator: 0,
        rules: [{ leftSource: 1, leftOperand: "Tags", operator: 0, rightSource: 0, rightOperand: "email", rightOperands: [], staticValue: null }],
        nestedGroups: [],
      },
    };
    render(<Harness initial={tagsIncludesUser} onChange={onChange} />);
    const where = screen.getByRole("group", { name: "Where" });
    expect(within(where).getByRole("combobox", { name: "Where operator" })).toHaveTextContent("Includes");
    expect(within(within(where).getByRole("group", { name: "Current user value" })).getByRole("button", { name: "Email" })).toHaveAttribute(
      "aria-pressed",
      "true",
    );

    await user.click(within(where).getByRole("combobox", { name: "Where operator" }));
    const operators = within(screen.getByRole("listbox")).getAllByRole("option").map((o) => o.textContent);
    expect(operators).toEqual(["Includes", "Doesn't include", "Contains", "Does not contain", "Is null", "Is not null"]);

    // Contains takes a fixed value only: the current-user value gives way to a typed one.
    await user.click(within(screen.getByRole("listbox")).getByRole("option", { name: "Contains" }));
    const stored = onChange.mock.lastCall?.[0].filter.rules[0];
    expect(stored).toMatchObject({ operator: 6, rightSource: 2, staticValue: null });
    expect(within(where).queryByRole("group", { name: "Compare with" })).not.toBeInTheDocument();
    expect(within(where).getByRole("textbox", { name: "Value" })).toBeInTheDocument();
  });

  it("flags a stored Contains on a list field that compares with the current user", () => {
    const legacy: PolicyReference = {
      schemaName: "Employee",
      fieldName: "DepartmentId",
      filter: {
        logicalOperator: 0,
        rules: [{ leftSource: 1, leftOperand: "Tags", operator: 6, rightSource: 0, rightOperand: "email", rightOperands: [], staticValue: null }],
        nestedGroups: [],
      },
    };
    render(<Harness initial={legacy} />);
    expect(within(screen.getByRole("group", { name: "Where" })).getByRole("alert")).toHaveTextContent(
      "Use 'includes' to compare a list with the current user.",
    );
  });

  it("adds WHERE conditions and switches All / Any", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<Harness initial={{ schemaName: "Employee", fieldName: "DepartmentId" }} onChange={onChange} />);
    await user.click(screen.getByRole("button", { name: "Add condition" }));
    expect(onChange.mock.lastCall?.[0].filter.rules).toHaveLength(1);
    const anyMatches = screen.getByRole("button", { name: "Any matches" });
    expect(anyMatches).toHaveAttribute("aria-pressed", "false");
    expect(screen.getByRole("button", { name: "All match" })).toHaveAttribute("aria-pressed", "true");
    await user.click(anyMatches);
    expect(onChange.mock.lastCall?.[0].filter.logicalOperator).toBe(1);
    expect(screen.getByRole("button", { name: "Any matches" })).toHaveAttribute("aria-pressed", "true");
  });

  it("stores an In condition's fixed values the way the access editor does", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(
      <Harness
        onChange={onChange}
        initial={{
          schemaName: "Employee",
          fieldName: "DepartmentId",
          filter: {
            logicalOperator: 0,
            rules: [
              { leftSource: 1, leftOperand: "DepartmentId", operator: 0, rightSource: 2, rightOperand: "", rightOperands: [], staticValue: null },
            ],
            nestedGroups: [],
          },
        }}
      />,
    );
    await user.click(screen.getByRole("combobox", { name: "Where operator" }));
    await user.click(within(screen.getByRole("listbox")).getByRole("option", { name: "In" }));
    await user.type(screen.getByRole("textbox", { name: "Value" }), "d-1, d-2");

    const row = { source: "schema-field", field: "DepartmentId", operator: "IN", compareSource: "static-value", compareValue: "d-1, d-2" };
    const stored = onChange.mock.lastCall?.[0].filter.rules[0];
    expect(stored).toEqual(gatewayFormRowToPolicyRule(row));
    expect(stored).toEqual(idpFormRowToPolicyRule(row));
    expect(stored.staticValue).toBe("d-1, d-2");
  });

  it("flags a WHERE condition that compares with a record field and leaves it as stored", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(
      <Harness
        onChange={onChange}
        initial={{
          schemaName: "Employee",
          fieldName: "DepartmentId",
          filter: {
            logicalOperator: 0,
            rules: [
              { leftSource: 1, leftOperand: "UserId", operator: 0, rightSource: 1, rightOperand: "OwnerId", rightOperands: [], staticValue: null },
            ],
            nestedGroups: [],
          },
        }}
      />,
    );
    const where = screen.getByRole("group", { name: "Where" });
    expect(within(where).getByRole("alert")).toHaveTextContent(
      "This condition compares with a field of the record, which isn't allowed here. Choose a fixed value or the current user.",
    );
    const compareWith = within(where).getByRole("group", { name: "Compare with" });
    for (const button of within(compareWith).getAllByRole("button")) {
      expect(button).toHaveAttribute("aria-pressed", "false");
    }
    expect(within(where).queryByRole("textbox", { name: "Value" })).not.toBeInTheDocument();
    expect(within(where).queryByRole("group", { name: "Current user value" })).not.toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalled();

    await user.click(within(compareWith).getByRole("button", { name: "Current user" }));
    expect(onChange.mock.lastCall?.[0].filter.rules[0]).toMatchObject({ rightSource: 0, rightOperand: "userId" });
    expect(within(where).queryByRole("alert")).not.toBeInTheDocument();
  });

  it("removing a nested group's last condition removes the group", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(
      <Harness
        onChange={onChange}
        initial={{
          ...MY_DEPARTMENT,
          filter: {
            ...MY_DEPARTMENT.filter!,
            nestedGroups: [
              {
                logicalOperator: 1,
                rules: [{ leftSource: 1, leftOperand: "Age", operator: 2, rightSource: 2, rightOperand: "", rightOperands: [], staticValue: "30" }],
                nestedGroups: [],
              },
            ],
          },
        }}
      />,
    );
    const nested = screen.getByRole("group", { name: "Where group" });
    await user.click(within(nested).getByRole("button", { name: "Remove condition" }));
    expect(screen.queryByRole("group", { name: "Where group" })).not.toBeInTheDocument();
    expect(onChange.mock.lastCall?.[0].filter.nestedGroups).toEqual([]);
    expect(onChange.mock.lastCall?.[0].filter.rules).toHaveLength(1);
  });

  it("nests WHERE groups at most 3 levels deep", async () => {
    const user = userEvent.setup();
    render(<Harness initial={MY_DEPARTMENT} />);
    await user.click(screen.getByRole("button", { name: "Add group" }));
    const level2 = screen.getAllByRole("group", { name: "Where group" });
    expect(level2).toHaveLength(1);
    await user.click(within(level2[0]).getByRole("button", { name: "Add group" }));
    const level3 = screen.getAllByRole("group", { name: "Where group" });
    expect(level3).toHaveLength(2);
    expect(within(level3[1]).queryByRole("button", { name: "Add group" })).not.toBeInTheDocument();
  });

  it("a target schema that no longer exists is struck through with a warning", () => {
    render(<Harness initial={{ schemaName: "Ghost", fieldName: "Code" }} />);
    const trigger = screen.getByRole("combobox", { name: "Target schema" });
    expect(within(trigger).getByText("Ghost")).toHaveClass("line-through");
    expect(screen.getByRole("alert")).toHaveTextContent("Ghost can't be found");
  });

  it("a target field or WHERE field that no longer exists is struck through with a warning", () => {
    render(
      <Harness
        initial={{
          schemaName: "Employee",
          fieldName: "TeamId",
          filter: {
            logicalOperator: 0,
            rules: [
              { leftSource: 1, leftOperand: "Login", operator: 0, rightSource: 0, rightOperand: "userId", rightOperands: [], staticValue: null },
            ],
            nestedGroups: [],
          },
        }}
      />,
    );
    expect(within(screen.getByRole("combobox", { name: "Target field" })).getByText("TeamId")).toHaveClass("line-through");
    expect(within(screen.getByRole("combobox", { name: "Where field" })).getByText("Login")).toHaveClass("line-through");
    const alerts = screen.getAllByRole("alert").map((a) => a.textContent);
    expect(alerts.some((a) => a?.includes("TeamId can't be found on Employee"))).toBe(true);
    expect(alerts.some((a) => a?.includes("Login can't be found on Employee"))).toBe(true);
  });

  it("a system schema's policy pointing at a tenant schema says only system schemas can be looked into", () => {
    render(<Harness isSystemPolicy initial={{ schemaName: "Employee", fieldName: "DepartmentId" }} />);
    expect(within(screen.getByRole("combobox", { name: "Target schema" })).getByText("Employee")).toHaveClass("line-through");
    expect(screen.getByRole("alert")).toHaveTextContent("A rule on a system schema can only look into system schemas.");
  });

  it("does not flag a target while the schemas are still loading", () => {
    render(<Harness initial={MY_DEPARTMENT} schemas={undefined as unknown as PolicyReferenceTargetSchema[]} />);
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });
});

describe("PolicyReferenceNote", () => {
  it("shows the note copy for the lookup", () => {
    render(<PolicyReferenceNote reference={MY_DEPARTMENT} />);
    expect(screen.getByRole("note")).toHaveTextContent(
      "This rule looks up Employee once per request. Employee's own access rules aren't applied to that lookup, and only matching values are collected. If the lookup finds more than 5,000 values, or Employee or a field it uses is deleted or renamed, this rule gives no access. To keep it fast, add an index on Employee over UserId, DepartmentId.",
    );
  });
});
