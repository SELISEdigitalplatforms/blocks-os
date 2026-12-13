import { describe, expect, it } from "vitest";
import {
  BASE_ENTITY_ACCESS_FIELD_NAMES,
  OPERATION_ACCESS_PREVIEW,
  OPERATION_ACCESS_SCHEMA,
  findChildSchemaByType,
  getPreviewFieldType,
  isBaseEntityAccessField,
} from "@/modules/data/data-gateway/utils/schema-structure.utils";
import type { ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";

const schema = (schemaName: string): ISchemaDetails =>
  ({ schemaName }) as ISchemaDetails;

describe("schema-structure.utils", () => {
  describe("findChildSchemaByType", () => {
    const items = [schema("Product"), schema("Order"), schema("Customer")];

    it("matches case-insensitively and ignoring surrounding whitespace", () => {
      expect(findChildSchemaByType(items, "product")).toBe(items[0]);
      expect(findChildSchemaByType(items, "  ORDER  ")).toBe(items[1]);
    });

    it("returns undefined when nothing matches", () => {
      expect(findChildSchemaByType(items, "Unknown")).toBeUndefined();
    });

    it("returns undefined for an undefined type", () => {
      expect(findChildSchemaByType(items, undefined)).toBeUndefined();
    });

    it("returns undefined for an empty item list", () => {
      expect(findChildSchemaByType([], "Product")).toBeUndefined();
    });

    it("gives the base entity's access lists (OperationAccess) their fixed shape, as no project schema holds it", () => {
      const access = findChildSchemaByType(items, "OperationAccess");
      expect(access).toBe(OPERATION_ACCESS_SCHEMA);
      expect(access?.fields.map((f) => [f.name, f.type, f.isArray])).toEqual([
        ["Roles", "String", true],
        ["UserIds", "String", true],
        ["Permissions", "String", true],
      ]);
    });

    it("prefers a project's own schema named OperationAccess", () => {
      const own = schema("OperationAccess");
      expect(findChildSchemaByType([own], "operationaccess")).toBe(own);
    });
  });

  describe("getPreviewFieldType", () => {
    it("returns empty string for missing type", () => {
      expect(getPreviewFieldType()).toBe("");
      expect(getPreviewFieldType(undefined)).toBe("");
    });

    it("maps known types via PREVIEW_TYPE_MAP", () => {
      expect(getPreviewFieldType("String")).toBe("string");
      expect(getPreviewFieldType("Int")).toBe("integer");
      expect(getPreviewFieldType("Long")).toBe("long");
      expect(getPreviewFieldType("DateTime")).toBe("datetime");
    });

    // Without an entry GeoJson would still resolve, via the lower-casing
    // fallback that exists for Dto schema names — so the mapping is what
    // distinguishes it as a known scalar rather than a schema reference.
    it("maps GeoJson to its preview type", () => {
      expect(getPreviewFieldType("GeoJson")).toBe("geojson");
    });

    it("trims input before mapping", () => {
      expect(getPreviewFieldType("  Boolean  ")).toBe("boolean");
    });

    it("lower-cases unknown types as a fallback", () => {
      expect(getPreviewFieldType("CustomType")).toBe("customtype");
      expect(getPreviewFieldType(" MyDto ")).toBe("mydto");
    });
  });

  describe("OPERATION_ACCESS_PREVIEW (#144)", () => {
    it("is the access lists' preview, with the same keys as OPERATION_ACCESS_SCHEMA", () => {
      expect(OPERATION_ACCESS_PREVIEW).toEqual({ Roles: ["string"], UserIds: ["string"], Permissions: ["string"] });
      expect(Object.keys(OPERATION_ACCESS_PREVIEW)).toEqual(OPERATION_ACCESS_SCHEMA.fields.map((f) => f.name));
      expect(Object.isFrozen(OPERATION_ACCESS_PREVIEW)).toBe(true);
    });
  });

  describe("isBaseEntityAccessField (#144)", () => {
    it.each(BASE_ENTITY_ACCESS_FIELD_NAMES)("is true for %s typed OperationAccess, ignoring surrounding spaces", (name) => {
      expect(isBaseEntityAccessField(name, "OperationAccess")).toBe(true);
      expect(isBaseEntityAccessField(` ${name} `, " OperationAccess ")).toBe(true);
    });

    it.each([
      ["a lower-case name", "create", "OperationAccess"],
      ["another field", "Approvers", "OperationAccess"],
      ["a lower-case type", "Create", "operationaccess"],
      ["another type", "Create", "String"],
      ["no type", "Create", undefined],
      ["a null type", "Create", null],
      ["no name", undefined, "OperationAccess"],
    ])("is false for %s", (_label, name, type) => {
      expect(isBaseEntityAccessField(name, type)).toBe(false);
    });
  });
});
