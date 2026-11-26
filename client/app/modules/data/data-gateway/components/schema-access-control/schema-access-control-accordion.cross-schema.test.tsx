import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";

vi.mock("@/modules/data/data-gateway/hooks/use-configuration", () => ({
  useDeletePolicy: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));

import { SchemaAccessControlAccordion } from "@/modules/data/data-gateway/components/schema-access-control/schema-access-control-accordion";

type Policy = NonNullable<Parameters<typeof SchemaAccessControlAccordion>[0]["policies"]>[number];

const policyOf = (name: string, rules: unknown[]) =>
  ({ itemId: name, policyName: name, fieldNames: [], operation: 0, ruleGroup: { logicalOperator: 0, rules, nestedGroups: [] } }) as unknown as Policy;

const equalsStatic = { leftSource: 1, leftOperand: "title", operator: 0, rightSource: 2, rightOperand: "", staticValue: "abc" };
const lookup = {
  leftSource: 1,
  leftOperand: "DepartmentId",
  operator: 15,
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

describe("SchemaAccessControlAccordion: Another schema rules", () => {
  it("says each lookup rule on one line under the set's name, and what it checks when opened", async () => {
    const user = userEvent.setup();
    render(<SchemaAccessControlAccordion policies={[policyOf("My department", [equalsStatic, lookup])]} />);

    const header = screen.getByRole("button", { name: /^My department/ });
    expect(header).toHaveTextContent("2 rules · match all");
    expect(header).not.toHaveTextContent("looks into");
    expect(header).toHaveTextContent("DepartmentId exists in Employee.DepartmentId where UserId = your UserId");

    await user.click(header);
    expect(screen.getByText("the record's DepartmentId is an Employee DepartmentId where UserId is the current user")).toBeInTheDocument();
    expect(screen.getByText("the record's title equals “abc”")).toBeInTheDocument();
  });

  it("reads a set without lookups exactly as before", async () => {
    const user = userEvent.setup();
    render(<SchemaAccessControlAccordion policies={[policyOf("Plain", [equalsStatic])]} />);

    const header = screen.getByRole("button", { name: /^Plain/ });
    expect(header.textContent).toBe("Plain1 rule · match all");
    await user.click(header);
    expect(screen.getByText("the record's title equals “abc”")).toBeInTheDocument();
  });
});
