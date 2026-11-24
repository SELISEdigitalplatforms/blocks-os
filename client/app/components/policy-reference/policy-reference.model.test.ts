import { describe, expect, it } from "vitest";

import { REFERENCE_OPERATOR, whereStaticValue } from "@/components/policy-reference/policy-reference.model";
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
