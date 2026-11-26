import { describe, expect, it } from "vitest";
import {
  formGroupToPolicyGroup,
  formRowToPolicyRule,
  policyRuleToFormRow,
} from "@/modules/data/data-gateway/utils/schema-access-control.utils";
import type { IPolicyRule } from "@/modules/data/data-gateway/models/data-service";

const reference = {
  schemaName: "Orders",
  fieldName: "customerId",
  filter: { logicalOperator: 0, rules: [], nestedGroups: [] },
};

const row = (operator: string, extra: object = {}) => ({
  source: "schema-field",
  field: "id",
  operator,
  compareSource: "",
  compareValue: "",
  ...extra,
});

describe("cross-schema rule payload", () => {
  it.each([
    ["EXISTS_IN", 15],
    ["NOT_EXISTS_IN", 16],
  ])("sends %s as %i with the reference unchanged", (operator, number) => {
    const rule = formRowToPolicyRule(row(operator, { reference }));
    expect(rule.operator).toBe(number);
    expect(rule.reference).toEqual(reference);
  });

  it("omits the reference for other operators", () => {
    const rule = formRowToPolicyRule(row("EQUAL", { reference }));
    expect(rule).not.toHaveProperty("reference");
  });

  it("omits the reference key when a cross-schema row has none yet", () => {
    expect(formRowToPolicyRule(row("EXISTS_IN"))).not.toHaveProperty("reference");
  });

  it("keeps the reference through a group conversion", () => {
    const group = formGroupToPolicyGroup({
      logicalOperator: "AND",
      rules: [row("EXISTS_IN", { reference })],
      nestedGroups: [],
    });
    expect(group.rules[0].reference).toEqual(reference);
  });

  it("reads a stored rule back into a form row with its reference", () => {
    const stored: IPolicyRule = {
      leftSource: 1, leftOperand: "id", operator: 16, rightSource: 2,
      rightOperand: "", staticValue: null, reference,
    };
    const form = policyRuleToFormRow(stored);
    expect(form.operator).toBe("NOT_EXISTS_IN");
    expect(form.reference).toEqual(reference);
  });

  it("gives an ordinary stored rule no reference on its form row", () => {
    const stored: IPolicyRule = {
      leftSource: 0, leftOperand: "email", operator: 0, rightSource: 2,
      rightOperand: "", staticValue: "a",
    };
    expect(policyRuleToFormRow(stored)).not.toHaveProperty("reference");
  });
});
