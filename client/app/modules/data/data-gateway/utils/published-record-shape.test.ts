import { describe, expect, it } from "vitest";
import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import {
  resolveInsertableFields,
  resolvePublishedRecordShape,
  type PublishedRecordShape,
} from "@/modules/data/data-gateway/utils/published-record-shape";

type Ref = { kind: string; name: string | null; ofType: Ref | null };

const named = (kind: string, name: string): Ref => ({ kind, name, ofType: null });
const scalar = (name = "String"): Ref => named("SCALAR", name);
const object = (name: string): Ref => named("OBJECT", name);
const input = (name: string): Ref => named("INPUT_OBJECT", name);
const enumRef = (name: string): Ref => named("ENUM", name);
const nonNull = (ofType: Ref): Ref => ({ kind: "NON_NULL", name: null, ofType });
const list = (ofType: Ref): Ref => ({ kind: "LIST", name: null, ofType });

type Field = { name: string; type: unknown };
const field = (name: string, type: unknown): Field => ({ name, type });

const objectType = (name: string, fields: unknown[]) => ({
  kind: "OBJECT",
  name,
  fields,
  inputFields: null,
});
const inputType = (name: string, inputFields: unknown) => ({
  kind: "INPUT_OBJECT",
  name,
  fields: null,
  inputFields,
});
const scalarType = (name: string) => ({ kind: "SCALAR", name });
const enumType = (name: string, enumValues: unknown) => ({ kind: "ENUM", name, enumValues });

const BUILT_IN_SCALARS = ["String", "Int", "Float", "Boolean", "DateTime", "GeoJson", "ID"].map(
  scalarType,
);

/** `Query.getOrders → OrderResult.items: [Order!]!` and `OrderUpdateInput`, as the gateway builds them. */
function introspection(itemFields: Field[], updateFields: unknown, extraTypes: unknown[] = []) {
  return {
    data: {
      __schema: {
        queryType: { name: "Query" },
        types: [
          objectType("Query", [field("getOrders", object("OrderResult"))]),
          objectType("OrderResult", [
            field("totalCount", nonNull(scalar("Int"))),
            field("items", nonNull(list(nonNull(object("Order"))))),
          ]),
          objectType("Order", itemFields),
          ...(updateFields === undefined ? [] : [inputType("OrderUpdateInput", updateFields)]),
          ...BUILT_IN_SCALARS,
          ...extraTypes,
        ],
      },
    },
  };
}

function ok(shape: PublishedRecordShape) {
  if (shape.status !== "ok") throw new Error(`expected ok, got ${shape.status}`);
  return shape;
}

const BASE_ITEM_FIELDS = [
  field("ItemId", nonNull(scalar("String"))),
  field("CreatedDate", scalar("DateTime")),
  field("LastUpdatedDate", nonNull(scalar("DateTime"))),
  field("OrganizationId", scalar()),
  field("Tags", list(scalar())),
  field("Language", scalar()),
];

describe("resolvePublishedRecordShape", () => {
  describe("C9: unavailable", () => {
    it.each([
      ["undefined", undefined],
      ["null", null],
      ["a string", "not an introspection"],
      ["no data", {}],
      ["data without __schema", { data: {} }],
      [
        "types that are not an array",
        { data: { __schema: { queryType: { name: "Query" }, types: {} } } },
      ],
      ["a query type without a name", { data: { __schema: { queryType: {}, types: [] } } }],
      [
        "a query type that is missing",
        { data: { __schema: { queryType: { name: "Query" }, types: [] } } },
      ],
    ])("C9: gives unavailable for %s", (_label, raw) => {
      expect(resolvePublishedRecordShape(raw, "Order")).toEqual({ status: "unavailable" });
    });

    it("C9: gives unavailable for an empty schema name", () => {
      expect(
        resolvePublishedRecordShape(introspection([field("Title", scalar())], []), ""),
      ).toEqual({
        status: "unavailable",
      });
    });

    it("C9: gives unavailable when <Item>UpdateInput is missing", () => {
      expect(
        resolvePublishedRecordShape(introspection([field("Title", scalar())], undefined), "Order"),
      ).toEqual({
        status: "unavailable",
      });
    });

    it("C9: gives unavailable when <Item>UpdateInput is not an INPUT_OBJECT", () => {
      const raw = introspection([field("Title", scalar())], undefined, [
        objectType("OrderUpdateInput", []),
      ]);
      expect(resolvePublishedRecordShape(raw, "Order")).toEqual({ status: "unavailable" });
    });

    it("C9: gives unavailable when <Item>UpdateInput has no input field list", () => {
      expect(
        resolvePublishedRecordShape(introspection([field("Title", scalar())], null), "Order"),
      ).toEqual({
        status: "unavailable",
      });
    });

    it("C9: gives unavailable when the result type has no items field", () => {
      const raw = introspection([field("Title", scalar())], []);
      const resultType = raw.data.__schema.types[1] as { fields: Field[] };
      resultType.fields = [field("totalCount", scalar("Int"))];
      expect(resolvePublishedRecordShape(raw, "Order")).toEqual({ status: "unavailable" });
    });

    it("C9: gives unavailable when the item type is not an OBJECT", () => {
      const raw = introspection([field("Title", scalar())], []);
      (raw.data.__schema.types[2] as { kind: string }).kind = "SCALAR";
      expect(resolvePublishedRecordShape(raw, "Order")).toEqual({ status: "unavailable" });
    });

    it("C9: gives unavailable when the query type is not an OBJECT", () => {
      const raw = introspection([field("Title", scalar())], []);
      (raw.data.__schema.types[0] as { kind: string }).kind = "INPUT_OBJECT";
      expect(resolvePublishedRecordShape(raw, "Order")).toEqual({ status: "unavailable" });
    });

    it("C9: gives unavailable, without throwing, when a getter of the input object throws", () => {
      const updateInput = { kind: "INPUT_OBJECT", name: "OrderUpdateInput" };
      Object.defineProperty(updateInput, "inputFields", {
        get() {
          throw new Error("boom");
        },
      });
      const raw = introspection([field("Title", scalar())], undefined, [updateInput]);
      expect(() => resolvePublishedRecordShape(raw, "Order")).not.toThrow();
      expect(resolvePublishedRecordShape(raw, "Order")).toEqual({ status: "unavailable" });
    });

    it("C9: gives unavailable when a getter of the introspection root throws", () => {
      const raw = {};
      Object.defineProperty(raw, "data", {
        get() {
          throw new Error("boom");
        },
      });
      expect(resolvePublishedRecordShape(raw, "Order")).toEqual({ status: "unavailable" });
    });
  });

  it("C8: gives not-on-gateway when the query type has no get<Schema>s", () => {
    expect(
      resolvePublishedRecordShape(introspection([field("Title", scalar())], []), "Invoice"),
    ).toEqual({
      status: "not-on-gateway",
    });
  });

  describe("ok", () => {
    it("H4: maps every known scalar by name and keeps NON_NULL unwrapped", () => {
      const raw = introspection(
        [field("Title", scalar())],
        [
          field("Title", nonNull(scalar("String"))),
          field("Count", scalar("Int")),
          field("Price", nonNull(scalar("Float"))),
          field("Active", scalar("Boolean")),
          field("DueDate", scalar("DateTime")),
          field("Location", scalar("GeoJson")),
        ],
      );
      expect(ok(resolvePublishedRecordShape(raw, "Order")).editable).toEqual<ShapeField[]>([
        { name: "Title", type: "String", isArray: false, isBase: false },
        { name: "Count", type: "Int", isArray: false, isBase: false },
        { name: "Price", type: "Float", isArray: false, isBase: false },
        { name: "Active", type: "Boolean", isArray: false, isBase: false },
        { name: "DueDate", type: "DateTime", isArray: false, isBase: false },
        { name: "Location", type: "GeoJson", isArray: false, isBase: false },
      ]);
    });

    it("H4: maps ID, an unknown custom scalar, a missing type and an OBJECT to String", () => {
      const raw = introspection(
        [field("Title", scalar())],
        [
          field("RefId", scalar("ID")),
          field("Money", scalar("Decimal")),
          field("Ghost", scalar("NotInTypes")),
          field("Nameless", { kind: "NON_NULL", name: null, ofType: "not a type ref" }),
          field("Obj", object("SomeObject")),
        ],
        [scalarType("Decimal"), objectType("SomeObject", [])],
      );
      const editable = ok(resolvePublishedRecordShape(raw, "Order")).editable;
      expect(editable.map((f) => [f.name, f.type])).toEqual([
        ["RefId", "String"],
        ["Money", "String"],
        ["Ghost", "String"],
        ["Nameless", "String"],
        ["Obj", "String"],
      ]);
    });

    it("H15: maps an ENUM to Enum with exactly its published value names", () => {
      const raw = introspection(
        [field("Title", scalar())],
        [field("Status", nonNull(enumRef("OrderStatus"))), field("Odd", enumRef("OddEnum"))],
        [
          enumType("OrderStatus", [{ name: "Open" }, { name: "Closed" }, null, { name: 3 }, "x"]),
          enumType("OddEnum", null),
        ],
      );
      const [status, odd] = ok(resolvePublishedRecordShape(raw, "Order")).editable;
      expect(status).toEqual({
        name: "Status",
        type: "Enum",
        isArray: false,
        isBase: false,
        enumValues: ["Open", "Closed"],
      });
      expect(odd.enumValues).toEqual([]);
    });

    it("H4: an outer LIST gives isArray, also under NON_NULL and for a nested list", () => {
      const raw = introspection(
        [field("Title", scalar())],
        [
          field("Labels", list(scalar())),
          field("Codes", nonNull(list(nonNull(scalar("Int"))))),
          field("Grid", list(list(scalar("Float")))),
        ],
      );
      expect(
        ok(resolvePublishedRecordShape(raw, "Order")).editable.map((f) => [
          f.name,
          f.type,
          f.isArray,
        ]),
      ).toEqual([
        ["Labels", "String", true],
        ["Codes", "Int", true],
        ["Grid", "Float", true],
      ]);
    });

    it("H4: maps a nested INPUT_OBJECT with its children recursively", () => {
      const raw = introspection(
        [field("Title", scalar())],
        [field("Address", input("AddressInput")), field("Lines", list(input("LineInput")))],
        [
          inputType("AddressInput", [
            field("Street", scalar()),
            field("Geo", input("GeoInput")),
            { name: 7, type: scalar() },
            { name: "NoType" },
            null,
          ]),
          inputType("GeoInput", [field("Lat", scalar("Float")), field("Lng", scalar("Float"))]),
          inputType("LineInput", [field("Qty", nonNull(scalar("Int")))]),
        ],
      );
      const [address, lines] = ok(resolvePublishedRecordShape(raw, "Order")).editable;
      expect(address).toEqual({
        name: "Address",
        type: "AddressInput",
        isArray: false,
        isBase: false,
        children: [
          { name: "Street", type: "String", isArray: false, isBase: false },
          {
            name: "Geo",
            type: "GeoInput",
            isArray: false,
            isBase: false,
            children: [
              { name: "Lat", type: "Float", isArray: false, isBase: false },
              { name: "Lng", type: "Float", isArray: false, isBase: false },
            ],
          },
        ],
      });
      expect(lines).toEqual({
        name: "Lines",
        type: "LineInput",
        isArray: true,
        isBase: false,
        children: [{ name: "Qty", type: "Int", isArray: false, isBase: false }],
      });
    });

    it("H4: an INPUT_OBJECT without an input field list has no children", () => {
      const raw = introspection(
        [field("Title", scalar())],
        [field("Meta", input("MetaInput"))],
        [inputType("MetaInput", null)],
      );
      expect(ok(resolvePublishedRecordShape(raw, "Order")).editable[0]).toEqual({
        name: "Meta",
        type: "MetaInput",
        isArray: false,
        isBase: false,
        children: [],
      });
    });

    it("stops at a cycle: a type already on the path keeps its name and gets no children", () => {
      const raw = introspection(
        [field("Title", scalar())],
        [field("Node", input("NodeInput"))],
        [inputType("NodeInput", [field("Value", scalar()), field("Next", input("NodeInput"))])],
      );
      const [node] = ok(resolvePublishedRecordShape(raw, "Order")).editable;
      expect(node.children).toEqual([
        { name: "Value", type: "String", isArray: false, isBase: false },
        { name: "Next", type: "NodeInput", isArray: false, isBase: false },
      ]);
    });

    it("stops at depth 30, as entity-shape does", () => {
      const levels = 40;
      const chain = Array.from({ length: levels }, (_, i) =>
        inputType(`L${i}Input`, [field("Leaf", scalar()), field("Down", input(`L${i + 1}Input`))]),
      );
      const raw = introspection(
        [field("Title", scalar())],
        [field("Deep", input("L0Input"))],
        chain,
      );
      let node: ShapeField | undefined = ok(resolvePublishedRecordShape(raw, "Order")).editable[0];
      let depth = 1;
      while (node?.children) {
        node = node.children.find((child) => child.name === "Down");
        depth += 1;
      }
      expect(depth).toBe(30);
      expect(node).toEqual({ name: "Down", type: "L29Input", isArray: false, isBase: false });
    });

    it("H4/C20: leaves out the read-only base fields, including OrganizationId, Tags and Language", () => {
      const raw = introspection(
        [...BASE_ITEM_FIELDS, field("Title", scalar())],
        [
          field("ItemId", scalar()),
          field("OrganizationId", scalar()),
          field("Title", scalar()),
          field("Tags", list(scalar())),
          field("Language", scalar()),
        ],
      );
      const shape = ok(resolvePublishedRecordShape(raw, "Order"));
      expect(shape.editable.map((f) => f.name)).toEqual(["Title"]);
      expect(shape.readOnly).toEqual([
        "ItemId",
        "CreatedDate",
        "LastUpdatedDate",
        "OrganizationId",
        "Tags",
        "Language",
      ]);
    });

    it("H4: keeps the published UpdateInput order", () => {
      const raw = introspection(
        [field("A", scalar()), field("B", scalar()), field("C", scalar())],
        [field("C", scalar()), field("A", scalar()), field("B", scalar())],
      );
      expect(ok(resolvePublishedRecordShape(raw, "Order")).editable.map((f) => f.name)).toEqual([
        "C",
        "A",
        "B",
      ]);
    });

    it("H18: a draft-only field is absent, since only the published introspection is read", () => {
      // The saved draft would add "Extra"; the published introspection does not have it.
      const raw = introspection(
        [field("ItemId", scalar()), field("Title", scalar())],
        [field("Title", scalar())],
      );
      const shape = ok(resolvePublishedRecordShape(raw, "Order"));
      expect(shape.editable.map((f) => f.name)).not.toContain("Extra");
      expect(shape.selectable).not.toContain("Extra");
      expect(shape.readOnly).not.toContain("Extra");
    });

    it("H19: a field removed in the draft but still published stays editable and selectable", () => {
      // "Legacy" is no longer in the saved draft, but the published schema still has it.
      const raw = introspection(
        [field("ItemId", scalar()), field("Title", scalar()), field("Legacy", scalar("Int"))],
        [field("Title", scalar()), field("Legacy", scalar("Int"))],
      );
      const shape = ok(resolvePublishedRecordShape(raw, "Order"));
      expect(shape.editable.map((f) => f.name)).toContain("Legacy");
      expect(shape.selectable).toContain("Legacy");
    });

    it("reports the item type, read-only, selectable and DateTime fields", () => {
      const raw = introspection(
        [
          ...BASE_ITEM_FIELDS,
          field("Title", scalar()),
          field("DueDate", nonNull(scalar("DateTime"))),
          field("Odd", "x"),
        ],
        [field("Title", scalar()), field("DueDate", scalar("DateTime"))],
      );
      const shape = ok(resolvePublishedRecordShape(raw, "Order"));
      expect(shape.itemTypeName).toBe("Order");
      expect(shape.selectable).toEqual([
        "ItemId",
        "CreatedDate",
        "LastUpdatedDate",
        "OrganizationId",
        "Tags",
        "Language",
        "Title",
        "DueDate",
        "Odd",
      ]);
      expect(shape.readOnly).toEqual([
        "ItemId",
        "CreatedDate",
        "LastUpdatedDate",
        "OrganizationId",
        "Tags",
        "Language",
        "Odd",
      ]);
      expect(shape.dateTimeFields).toEqual(["CreatedDate", "LastUpdatedDate", "DueDate"]);
    });

    it("gives an empty editable list when UpdateInput has only read-only fields", () => {
      const raw = introspection([field("ItemId", scalar())], [field("ItemId", scalar())]);
      const shape = ok(resolvePublishedRecordShape(raw, "Order"));
      expect(shape.editable).toEqual([]);
      expect(shape.readOnly).toEqual(["ItemId"]);
    });
  });
});

describe("resolveInsertableFields (#386 sample)", () => {
  const withInsert = (insertFields: unknown, extraTypes: unknown[] = []) =>
    introspection(
      [field("ItemId", scalar()), field("Name", scalar())],
      [],
      [inputType("OrderInsertInput", insertFields), ...extraTypes],
    );

  it("lists the InsertInput fields in published order without the base entity's fields", () => {
    const raw = withInsert(
      [
        field("ItemId", scalar()),
        field("Name", nonNull(scalar())),
        field("Tags", list(scalar())),
        field("Qty", scalar("Int")),
        field("Status", enumRef("Status")),
        field("Lines", list(input("LineInput"))),
        field("CreatedDate", scalar("DateTime")),
      ],
      [
        enumType("Status", [{ name: "Open" }, { name: "Closed" }]),
        inputType("LineInput", [field("Sku", scalar())]),
      ],
    );
    const result = resolveInsertableFields(raw, "Order");
    expect(result.status).toBe("ok");
    const fields = result.status === "ok" ? result.fields : [];
    expect(fields.map((f) => f.name)).toEqual(["Name", "Qty", "Status", "Lines"]);
    expect(fields[2]).toMatchObject({ type: "Enum", enumValues: ["Open", "Closed"] });
    expect(fields[3]).toMatchObject({
      type: "LineInput",
      isArray: true,
      children: [{ name: "Sku", type: "String" }],
    });
  });

  it("is unavailable without an InsertInput, without introspection or on a throwing read", () => {
    expect(resolveInsertableFields(introspection([field("Name", scalar())], []), "Order")).toEqual({
      status: "unavailable",
    });
    expect(resolveInsertableFields(undefined, "Order")).toEqual({ status: "unavailable" });
    expect(resolveInsertableFields(withInsert([]), "")).toEqual({ status: "unavailable" });
    const throwing = {
      data: {
        __schema: {
          get types(): never {
            throw new Error("boom");
          },
          queryType: { name: "Query" },
        },
      },
    };
    expect(resolveInsertableFields(throwing, "Order")).toEqual({ status: "unavailable" });
  });

  it("is not-on-gateway when the schema has no list query", () => {
    expect(resolveInsertableFields(withInsert([]), "Invoice")).toEqual({
      status: "not-on-gateway",
    });
  });
});
