import { describe, expect, it } from "vitest";
import type { IField, ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";
import {
  addReferencedSchemas,
  compareSchemaNames,
  findMissingReferences,
  getReferencedSchemaNames,
} from "./schema-references";

const field = (name: string, type: string, fields?: IField[]): IField => ({
  name,
  type,
  isArray: false,
  ...(fields ? { fields } : {}),
});

const schema = (schemaName: string, fields: IField[] = []): ISchemaDetails =>
  ({ id: `id-${schemaName}`, schemaName, fields }) as unknown as ISchemaDetails;

describe("schema-references", () => {
  it("finds nested-type references at any depth, ignoring scalar types and the schema itself", () => {
    const schemas = [
      schema("Order", [
        field("id", "String"),
        field("customer", "Customer"),
        field("lines", "OrderLine", [field("product", "Product", [field("self", "Order")])]),
      ]),
      schema("Customer"),
      schema("OrderLine"),
      schema("Product"),
    ];
    expect(getReferencedSchemaNames(schemas[0], schemas)).toEqual(["Customer", "OrderLine", "Product"]);
  });

  it("matches field types case-insensitively and returns the listed spelling", () => {
    const schemas = [schema("Order", [field("customer", " customer ")]), schema("Customer")];
    expect(getReferencedSchemaNames(schemas[0], schemas)).toEqual(["Customer"]);
  });

  it("ignores types that name no schema of the project", () => {
    const schemas = [schema("Order", [field("x", "Unknown"), field("y", "")])];
    expect(getReferencedSchemaNames(schemas[0], schemas)).toEqual([]);
  });

  it("ignores Reference / NotExistsIn validation-rule targets (C13, D33)", () => {
    const withRule = {
      ...field("customerId", "String"),
      validationRule: { ruleType: "Reference", referenceSchema: "Customer" },
    } as unknown as IField;
    const schemas = [schema("Order", [withRule]), schema("Customer")];
    expect(findMissingReferences(new Set(["Order"]), schemas)).toEqual([]);
  });

  it("lists every selected schema's unselected references, sorted (H6)", () => {
    const schemas = [
      schema("Order", [field("customer", "Customer"), field("address", "Address")]),
      schema("Invoice", [field("customer", "Customer")]),
      schema("Customer"),
      schema("Address"),
    ];
    expect(findMissingReferences(new Set(["Order", "Invoice", "Address"]), schemas)).toEqual([
      { schema: "Invoice", referenced: "Customer" },
      { schema: "Order", referenced: "Customer" },
    ]);
  });

  it("skips selected names the list does not hold", () => {
    expect(findMissingReferences(new Set(["Gone"]), [schema("Order")])).toEqual([]);
  });

  it("adds referenced schemas transitively and leaves no missing reference (H7)", () => {
    const schemas = [
      schema("Order", [field("customer", "Customer")]),
      schema("Customer", [field("address", "Address")]),
      schema("Address", [field("back", "Customer")]),
      schema("Other"),
    ];
    const closed = addReferencedSchemas(new Set(["Order"]), schemas);
    expect([...closed].sort(compareSchemaNames)).toEqual(["Address", "Customer", "Order"]);
    expect(findMissingReferences(closed, schemas)).toEqual([]);
  });

  it("keeps a selection without references unchanged", () => {
    const schemas = [schema("Other")];
    expect([...addReferencedSchemas(new Set(["Other", "Gone"]), schemas)]).toEqual(["Other", "Gone"]);
  });

  it("orders names ordinally, as the server does", () => {
    expect(["b", "B", "a", "a"].sort(compareSchemaNames)).toEqual(["B", "a", "a", "b"]);
  });
});
