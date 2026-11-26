import { describe, expect, it } from "vitest";
import {
  changeGroupOf,
  changeGroupTitle,
  changeLabel,
  groupChanges,
} from "@/modules/data/data-gateway/components/import-schema/change-labels";

const label = (field: string, fallback = "server label") => changeLabel({ field, label: fallback });

describe("import review change labels", () => {
  it.each([
    ["schema:description", "description"],
    ["schema:schemaType", "schema type"],
    ["access:read", "Schema read access"],
    ["field:email", "Field email"],
    ["field:email.isUniqueData", "Field email: unique"],
    ["field:address.city.type", "Field address.city: type"],
    ["field:my.field", "Field my.field"],
    ["policy:rls:p1:READ", "Row-level policy p1 (READ)"],
    ["policy:cls:a:b:UPDATE", "Column-level policy a:b (UPDATE)"],
    ["validation:email:Regex", "Rule Regex on email"],
    ["validation:email:Regex.errorMessage", "Rule Regex on email: error message"],
    ["index:email_1", "Index email_1"],
  ])("labels %s as %s", (field, expected) => {
    expect(label(field)).toBe(expected);
  });

  it("falls back to the server's label, then the address, for an address it does not know", () => {
    expect(label("future:thing")).toBe("server label");
    expect(label("future:thing", "")).toBe("future:thing");
    expect(label("policy:xls:p1:READ")).toBe("server label");
    expect(label("validation:nocolon")).toBe("server label");
    expect(label("schema:unknown")).toBe("server label");
  });

  it("groups changes in display order and leaves out empty groups (H3)", () => {
    const change = (field: string) => ({
      field,
      label: "",
      kind: "changed" as const,
      mine: "a",
      incoming: "b",
    });
    const groups = groupChanges([
      change("index:i"),
      change("field:f"),
      change("access:read"),
      change("schema:description"),
    ]);
    expect(groups.map((g) => g.group)).toEqual(["fields", "indexes"]);
    expect(groups[0].changes.map((c) => c.field)).toEqual([
      "field:f",
      "access:read",
      "schema:description",
    ]);
    expect(changeGroupOf("validation:f:Regex")).toBe("validations");
    expect(changeGroupOf("policy:rls:p:READ")).toBe("policies");
    expect(
      ["fields", "policies", "validations", "indexes"].map((g) => changeGroupTitle(g as never)),
    ).toEqual(["Fields and access", "Access policies", "Validation rules", "Indexes"]);
  });
});
