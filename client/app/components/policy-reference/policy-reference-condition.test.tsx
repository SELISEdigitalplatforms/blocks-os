import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it, vi } from "vitest";

import { PolicyReferenceCondition } from "@/components/policy-reference/policy-reference-condition";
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
  operator = "EXISTS_IN",
  onChange,
}: Readonly<{
  initial?: PolicyReference;
  leftFieldType?: string;
  isSystemPolicy?: boolean;
  schemas?: PolicyReferenceTargetSchema[];
  operator?: "EXISTS_IN" | "NOT_EXISTS_IN";
  onChange?: (reference: PolicyReference) => void;
}>) {
  const [value, setValue] = useState<PolicyReference | undefined>(initial);
  return (
    <PolicyReferenceCondition
      value={value}
      leftFieldType={leftFieldType}
      schemas={schemas}
      isSystemPolicy={isSystemPolicy}
      policySchemaName="Attendance"
      leftFieldName="EmployeeId"
      operator={operator}
      onChange={(next) => {
        setValue(next);
        onChange?.(next);
      }}
    />
  );
}

type User = ReturnType<typeof userEvent.setup>;

const openTargets = async (user: User) => {
  await user.click(screen.getByRole("combobox", { name: /^Target schema/ }));
  return screen.getByRole("listbox");
};

const where = () => screen.getByRole("group", { name: "Where conditions" });

/** Opens a chip's menu and returns its options' text. */
const menuOf = async (user: User, chip: HTMLElement) => {
  await user.click(chip);
  return within(screen.getByRole("listbox"))
    .getAllByRole("option")
    .map((o) => o.textContent ?? "");
};

const pick = async (user: User, name: string | RegExp) => {
  await user.click(within(screen.getByRole("listbox")).getByRole("option", { name }));
};

describe("PolicyReferenceCondition", () => {
  it("starts with a dashed Choose schema chip and a field chip that opens once a schema is picked", () => {
    render(<Harness />);
    expect(screen.getByRole("combobox", { name: "Target schema" })).toHaveTextContent("Choose schema");
    const field = screen.getByText("Field").closest("button");
    expect(field).toBeDisabled();
    expect(screen.queryByRole("group", { name: "Where conditions" })).not.toBeInTheDocument();
  });

  it("groups Your schemas and Platform: the policy's own schema is 'this schema', the others count their fields", async () => {
    const user = userEvent.setup();
    render(<Harness schemas={[...SCHEMAS, { schemaName: "Attendance", isSystemEntity: false, fields: [field("EmployeeId", "String")] }]} />);
    const list = await openTargets(user);
    expect(list).toHaveTextContent("Your schemas");
    expect(list).toHaveTextContent("Platform");
    expect(within(list).getByRole("option", { name: /^Employee/ })).toHaveTextContent("6 fields");
    expect(within(list).getByRole("option", { name: /^Department/ })).toHaveTextContent("1 field");
    expect(within(list).getByRole("option", { name: /^Attendance/ })).toHaveTextContent("this schema");
    expect(within(list).getByRole("option", { name: /^User/ })).toHaveTextContent("system");
  });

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

  it("offers only User and Role on a system schema's policy, and says why", async () => {
    const user = userEvent.setup();
    render(<Harness isSystemPolicy />);
    const list = await openTargets(user);
    const names = within(list).getAllByRole("option").map((o) => o.textContent ?? "");
    expect(names).toHaveLength(2);
    expect(names[0]).toMatch(/^User/);
    expect(names[1]).toMatch(/^Role/);
    expect(list).not.toHaveTextContent("Your schemas");
    expect(screen.getByText("Rules on system schemas look only into system schemas.")).toBeInTheDocument();
  });

  it("picking a schema picks its first type-compatible field, shown on the two chips", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<Harness leftFieldType="Int" onChange={onChange} />);
    await openTargets(user);
    await pick(user, /^Employee/);
    expect(onChange).toHaveBeenLastCalledWith({ schemaName: "Employee", fieldName: "Age" });
    expect(screen.getByRole("combobox", { name: "Target schema: Employee" })).toHaveTextContent("Employee");
    expect(screen.getByRole("combobox", { name: "Target field: Age" })).toBeEnabled();
  });

  it("picks the field from the field chip", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<Harness leftFieldType="Int" initial={{ schemaName: "Employee", fieldName: "Age" }} onChange={onChange} />);
    await user.click(screen.getByRole("combobox", { name: "Target field: Age" }));
    await pick(user, "Salary");
    expect(onChange).toHaveBeenLastCalledWith({ schemaName: "Employee", fieldName: "Salary" });
  });

  it("only type-compatible single-value fields of the target can be picked", async () => {
    const user = userEvent.setup();
    render(<Harness leftFieldType="Int" initial={{ schemaName: "Employee", fieldName: "Age" }} />);
    await user.click(screen.getByRole("combobox", { name: "Target field: Age" }));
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
    await user.click(screen.getByRole("combobox", { name: "Target field: ItemId" }));
    const list = screen.getByRole("listbox");
    expect(within(list).getByRole("option", { name: "ItemId" })).not.toHaveAttribute("aria-disabled", "true");
    expect(within(list).getByRole("option", { name: "Age" })).toHaveAttribute("aria-disabled", "true");
  });

  it("a WHERE condition is a row of chips: the target (fixed), its field, the operator, Auth and the user's value", () => {
    render(<Harness initial={MY_DEPARTMENT} />);
    const box = where();
    expect(within(box).getByText("where")).toBeInTheDocument();
    expect(within(box).getByRole("combobox", { name: "Where field: UserId" })).toBeInTheDocument();
    expect(within(box).getByRole("combobox", { name: "Where operator: Equal" })).toBeInTheDocument();
    expect(within(box).getByRole("combobox", { name: "Compare with: Auth" })).toBeInTheDocument();
    expect(within(box).getByRole("combobox", { name: "Current user value: UserId" })).toBeInTheDocument();
    // The first chip names the schema looked into and can't be changed there.
    const fixed = within(box).getAllByText("Employee")[0];
    expect(fixed.tagName).toBe("SPAN");
  });

  it("compares with Auth or Static Value only, and offers the current user's values", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<Harness initial={MY_DEPARTMENT} onChange={onChange} />);
    const box = where();
    expect(await menuOf(user, within(box).getByRole("combobox", { name: "Compare with: Auth" }))).toEqual(["Auth", "Static Value"]);
    await user.keyboard("{Escape}");
    expect(await menuOf(user, within(box).getByRole("combobox", { name: "Current user value: UserId" }))).toEqual([
      "UserId",
      "Email",
      "Roles",
      "Permissions",
      "OrganizationId",
      "TenantId",
    ]);
    await pick(user, "Email");
    expect(onChange.mock.lastCall?.[0].filter.rules[0]).toMatchObject({ rightSource: 0, rightOperand: "email" });

    await user.click(within(box).getByRole("combobox", { name: "Compare with: Auth" }));
    await pick(user, "Static Value");
    expect(onChange.mock.lastCall?.[0].filter.rules[0]).toMatchObject({ rightSource: 2, rightOperand: "", staticValue: null });
    expect(within(box).queryByRole("combobox", { name: /^Current user value/ })).not.toBeInTheDocument();
    await user.click(within(box).getByRole("button", { name: "Set value" }));
    await user.type(within(box).getByRole("textbox", { name: "Value" }), "u-7");
    expect(onChange.mock.lastCall?.[0].filter.rules[0]).toMatchObject({ rightSource: 2, staticValue: "u-7" });
    await user.keyboard("{Enter}");
    expect(within(box).getByRole("button", { name: "Value: u-7" })).toBeInTheDocument();
  });

  it("a WHERE condition's left side is a field of the target, and offers no lookups", async () => {
    const user = userEvent.setup();
    render(<Harness initial={MY_DEPARTMENT} />);
    const box = where();
    expect(await menuOf(user, within(box).getByRole("combobox", { name: "Where field: UserId" }))).toEqual([
      "ItemId",
      "UserId",
      "DepartmentId",
      "Age",
      "Salary",
      "Tags",
      "Active",
    ]);
    await user.keyboard("{Escape}");
    const operators = await menuOf(user, within(box).getByRole("combobox", { name: "Where operator: Equal" }));
    expect(operators.length).toBeGreaterThan(0);
    expect(operators.some((o) => /exist/i.test(o))).toBe(false);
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
    const box = where();
    expect(within(box).getByRole("combobox", { name: "Current user value: Email" })).toBeInTheDocument();
    const operators = await menuOf(user, within(box).getByRole("combobox", { name: "Where operator: Includes" }));
    expect(operators).toEqual(["Includes", "Doesn't include", "Contains", "Does not contain", "Is null", "Is not null"]);

    // Contains takes a fixed value only: the current-user value gives way to a typed one.
    await pick(user, "Contains");
    const stored = onChange.mock.lastCall?.[0].filter.rules[0];
    expect(stored).toMatchObject({ operator: 6, rightSource: 2, staticValue: null });
    expect(await menuOf(user, within(box).getByRole("combobox", { name: "Compare with: Static Value" }))).toEqual(["Static Value"]);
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
    expect(within(where()).getByRole("alert")).toHaveTextContent("Use 'includes' to compare a list with the current user.");
  });

  it("adds and removes WHERE conditions and switches All / Any", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<Harness initial={{ schemaName: "Employee", fieldName: "DepartmentId" }} onChange={onChange} />);
    await user.click(screen.getByRole("button", { name: "Add condition" }));
    expect(onChange.mock.lastCall?.[0].filter.rules).toHaveLength(1);
    await user.click(screen.getByRole("button", { name: "Add condition" }));
    expect(onChange.mock.lastCall?.[0].filter.rules).toHaveLength(2);
    const anyMatches = screen.getByRole("button", { name: "Any matches" });
    expect(anyMatches).toHaveAttribute("aria-pressed", "false");
    expect(screen.getByRole("button", { name: "All match" })).toHaveAttribute("aria-pressed", "true");
    await user.click(anyMatches);
    expect(onChange.mock.lastCall?.[0].filter.logicalOperator).toBe(1);
    expect(screen.getByRole("button", { name: "Any matches" })).toHaveAttribute("aria-pressed", "true");

    await user.click(screen.getAllByRole("button", { name: "Remove condition" })[0]);
    expect(onChange.mock.lastCall?.[0].filter.rules).toHaveLength(1);
    await user.click(screen.getByRole("button", { name: "Remove condition" }));
    // No condition left: the lookup collects from every row, and no empty filter is stored.
    expect(onChange.mock.lastCall?.[0]).toEqual({ schemaName: "Employee", fieldName: "DepartmentId" });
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
    await user.click(screen.getByRole("combobox", { name: "Where operator: Equal" }));
    await pick(user, "In");
    await user.click(screen.getByRole("button", { name: "Set value" }));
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
    const box = where();
    expect(within(box).getByRole("alert")).toHaveTextContent(
      "This condition compares with a field of the record, which isn't allowed here. Choose Auth or Static Value.",
    );
    expect(within(box).queryByRole("button", { name: /^Value/ })).not.toBeInTheDocument();
    expect(within(box).queryByRole("button", { name: /Set value/ })).not.toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalled();

    await user.click(within(box).getByRole("combobox", { name: "Compare with: Record field" }));
    await pick(user, "Auth");
    expect(onChange.mock.lastCall?.[0].filter.rules[0]).toMatchObject({ rightSource: 0, rightOperand: "userId" });
    expect(within(box).queryByRole("alert")).not.toBeInTheDocument();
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

  it("says the rule in one sentence under its row", () => {
    render(<Harness initial={MY_DEPARTMENT} />);
    expect(
      screen.getByText("Allows Attendance rows whose EmployeeId is the DepartmentId of an Employee where UserId is the current user."),
    ).toBeInTheDocument();
  });

  it("says a doesn't-exist rule and a rule with no WHERE in one sentence too", () => {
    render(<Harness operator="NOT_EXISTS_IN" initial={{ schemaName: "Department", fieldName: "Code" }} />);
    expect(screen.getByText("Allows Attendance rows whose EmployeeId isn't the Code of any Department.")).toBeInTheDocument();
  });

  it("shows the limits line, and How it works opens the full note", async () => {
    const user = userEvent.setup();
    render(<Harness initial={MY_DEPARTMENT} />);
    expect(screen.getByText("One lookup per request, up to 5,000 matches. Index Employee on UserId, DepartmentId.")).toBeInTheDocument();
    expect(screen.queryByRole("note")).not.toBeInTheDocument();
    const how = screen.getByRole("button", { name: "How it works" });
    expect(how).toHaveAttribute("aria-expanded", "false");
    await user.click(how);
    expect(how).toHaveAttribute("aria-expanded", "true");
    expect(screen.getByRole("note")).toHaveTextContent(
      "This rule looks up Employee once per request. Employee's own access rules aren't applied to that lookup, and only matching values are collected. If the lookup finds more than 5,000 values, or Employee or a field it uses is deleted or renamed, this rule gives no access. To keep it fast, add an index on Employee over UserId, DepartmentId.",
    );
  });

  it("a target schema that no longer exists shows both chips in the warning colour, with what to do", () => {
    render(<Harness initial={{ schemaName: "Ghost", fieldName: "Code" }} />);
    const chip = screen.getByRole("combobox", { name: "Target schema: Ghost · missing" });
    expect(chip).toHaveTextContent("Ghost · missing");
    expect(chip).toHaveClass("bg-warning-50");
    expect(screen.getByText("Code")).toHaveClass("bg-warning-50");
    expect(screen.getByRole("alert")).toHaveTextContent(
      "Ghost no longer exists, so this rule gives no access. Pick another schema or remove the rule.",
    );
    expect(screen.queryByRole("group", { name: "Where conditions" })).not.toBeInTheDocument();
  });

  it("a target field or WHERE field that no longer exists is shown in the warning colour", () => {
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
    expect(screen.getByRole("combobox", { name: "Target field: TeamId" })).toHaveClass("bg-warning-50");
    expect(screen.getByRole("combobox", { name: "Where field: Login" })).toHaveClass("bg-warning-50");
    const alerts = screen.getAllByRole("alert").map((a) => a.textContent);
    expect(alerts.some((a) => a?.includes("TeamId can't be found on Employee"))).toBe(true);
    expect(alerts.some((a) => a?.includes("Login can't be found on Employee"))).toBe(true);
  });

  it("a system schema's policy pointing at a tenant schema says only system schemas can be looked into", () => {
    render(<Harness isSystemPolicy initial={{ schemaName: "Employee", fieldName: "DepartmentId" }} />);
    expect(screen.getByRole("combobox", { name: "Target schema: Employee · missing" })).toHaveClass("bg-warning-50");
    expect(screen.getByRole("alert")).toHaveTextContent("A rule on a system schema can only look into system schemas.");
  });

  it("does not flag a target while the schemas are still loading", () => {
    render(<Harness initial={MY_DEPARTMENT} schemas={undefined as unknown as PolicyReferenceTargetSchema[]} />);
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });
});
