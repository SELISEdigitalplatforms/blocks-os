import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { mockProjectStoreFactory } from "@/test-utils/__mocks__";

vi.mock("@blocks-idp/data-access/gateway/hooks/use-configuration", () => ({
  useDeletePolicy: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  ...mockProjectStoreFactory(),
}));

import { SchemaAccessControlAccordion } from "./schema-access-control-accordion";

type Policy = NonNullable<Parameters<typeof SchemaAccessControlAccordion>[0]["policies"]>[number];

const policyOf = (name: string, rules: unknown[]) =>
  ({ itemId: name, policyName: name, fieldNames: [], operation: 0, ruleGroup: { logicalOperator: 0, rules, nestedGroups: [] } }) as unknown as Policy;

const equalsStatic = { leftSource: 1, leftOperand: "Region", operator: 0, rightSource: 2, rightOperand: "", staticValue: "eu" };
const lookup = {
  leftSource: 1,
  leftOperand: "OwnerName",
  operator: 16,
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

describe("SchemaAccessControlAccordion: Another schema rules", () => {
  it("says what a lookup rule checks, and that its set looks into the target", async () => {
    const user = userEvent.setup();
    render(<SchemaAccessControlAccordion policies={[policyOf("Not a user", [equalsStatic, lookup])]} />);

    const header = screen.getByRole("button", { name: /^Not a user/ });
    expect(header).toHaveTextContent("2 rules · match all · looks into User");

    await user.click(header);
    expect(screen.getByText("the record's OwnerName is not any User UserName where Email is the current user's Email")).toBeInTheDocument();
    expect(screen.getByText("the record's Region equals “eu”")).toBeInTheDocument();
  });

  it("reads a set without lookups exactly as before", async () => {
    const user = userEvent.setup();
    render(<SchemaAccessControlAccordion policies={[policyOf("Plain", [equalsStatic])]} />);

    const header = screen.getByRole("button", { name: /^Plain/ });
    expect(header.textContent).toBe("Plain1 rule · match all");
    await user.click(header);
    expect(screen.getByText("the record's Region equals “eu”")).toBeInTheDocument();
  });
});
