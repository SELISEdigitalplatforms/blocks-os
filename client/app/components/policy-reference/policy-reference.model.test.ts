import { describe, expect, it } from "vitest";

import {
  REFERENCE_OPERATOR,
  WHERE_OPERATORS,
  authValuesFor,
  lookupRules,
  whereOperatorKey,
  whereStaticValue,
} from "@/components/policy-reference/policy-reference.model";
import { formRowToPolicyRule as idpFormRowToPolicyRule } from "@/cross-modules/idp/data-access/gateway/utils/schema-access-control.utils";
import { formRowToPolicyRule as gatewayFormRowToPolicyRule } from "@/modules/data/data-gateway/utils/schema-access-control.utils";

describe("whereStaticValue", () => {
  it.each([
    ["IN", ""],
    ["IN", "a, b"],
    ["NOT_IN", "a,b"],
    ["EQUAL", ""],
    ["EQUAL", "a"],
    ["GREATER_THAN", "30"],
  ] as const)("stores %s %j as both access editors do", (operator, text) => {
    const row = { source: "schema-field", field: "Code", operator, compareSource: "static-value", compareValue: text };
    const value = whereStaticValue(REFERENCE_OPERATOR[operator], text);
    expect(value).toEqual(gatewayFormRowToPolicyRule(row).staticValue);
    expect(value).toEqual(idpFormRowToPolicyRule(row).staticValue);
  });
});

describe("a list field in a WHERE box", () => {
  const O = REFERENCE_OPERATOR;

  it("compares with the current user by includes / doesn't include, and keeps Contains for fixed values", () => {
    expect(WHERE_OPERATORS.list).toEqual([O.EQUAL, O.NOT_EQUAL, O.CONTAIN, O.NOT_CONTAIN, O.IS_NULL, O.IS_NOT_NULL]);
    expect(whereOperatorKey("list", O.EQUAL)).toBe("OP_INCLUDES");
    expect(whereOperatorKey("list", O.NOT_EQUAL)).toBe("OP_NOT_INCLUDES");
    expect(whereOperatorKey("list", O.CONTAIN)).toBe("OP_CONTAIN");
    expect(whereOperatorKey("text", O.EQUAL)).toBe("OP_EQUAL");
  });

  it("offers a current-user value only with includes / doesn't include", () => {
    const single = authValuesFor("list", O.EQUAL).map((a) => a.label);
    expect(single).toEqual(["UserId", "Email", "OrganizationId", "TenantId"]);
    expect(authValuesFor("list", O.NOT_EQUAL).map((a) => a.label)).toEqual(single);
    // Contains reads the value as a pattern: never with a current-user value.
    expect(authValuesFor("list", O.CONTAIN)).toEqual([]);
    expect(authValuesFor("list", O.NOT_CONTAIN)).toEqual([]);
    expect(authValuesFor("list", O.IS_NULL)).toEqual([]);
  });
});

describe("lookupRules", () => {
  it("lists the lookup rules at any depth, in order, leaving out one with no target yet", () => {
    const lookup = (field: string, schemaName = "Employee") => ({ operator: 15, leftOperand: field, reference: { schemaName, fieldName: "ItemId" } });
    const group = {
      rules: [lookup("A"), { operator: 0, leftOperand: "B" }, lookup("C", "")],
      nestedGroups: [{ rules: [lookup("D", "Role")], nestedGroups: [] }],
    };
    expect(lookupRules(group, (rule) => rule.operator === 15).map((rule) => rule.leftOperand)).toEqual(["A", "D"]);
    expect(lookupRules(undefined, () => true)).toEqual([]);
  });
});
