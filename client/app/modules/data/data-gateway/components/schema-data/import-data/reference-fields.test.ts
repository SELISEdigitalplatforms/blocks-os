import { describe, expect, it } from "vitest";
import type { IField } from "@/modules/data/data-gateway/models/data-service";
import { referenceFieldPathsOf } from "@/modules/data/data-gateway/components/schema-data/import-data/reference-fields";

const rule = (type: number, isDeleted = false) =>
  ({ isDeleted, validations: [{ type }] }) as unknown as IField["validationRule"];
const field = (name: string, extra: Partial<IField> = {}) => ({ name, ...extra }) as IField;

describe("referenceFieldPathsOf (T8)", () => {
  it("collects fields with a non-deleted Reference rule, top-level and inside DTOs, by path", () => {
    const fields = [
      field("Category", { validationRule: rule(12) }),
      field("Name", { validationRule: rule(1) }),
      field("Old", { validationRule: rule(12, true) }),
      field("Plain", { validationRule: null }),
      field("Address", { fields: [field("Country", { validationRule: rule(12) }), field("City")] }),
    ];
    expect([...referenceFieldPathsOf(fields)]).toEqual(["Category", "Address.Country"]);
  });

  it("is empty without fields or rules", () => {
    expect(referenceFieldPathsOf(undefined).size).toBe(0);
    expect(
      referenceFieldPathsOf([
        field("A", { validationRule: { isDeleted: false } as IField["validationRule"] }),
      ]).size,
    ).toBe(0);
  });
});
