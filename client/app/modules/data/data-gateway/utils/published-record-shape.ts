/**
 * The shape of one record as the **published** gateway schema describes it, for the Data tab's edit drawer.
 *
 * It reads only the GraphQL introspection the tab already loads (built by the gateway from the published snapshot),
 * so draft-only fields are absent, fields removed in the draft but still published are present, and types and enum
 * values are the published ones. The editable fields are the inputs of `<ItemType>UpdateInput`, which lists exactly
 * what an update may set, in published field order.
 */
import { readonlyPropertyNames } from "@/modules/data/data-gateway/constants/input-restrictions";
import { BASE_FIELD_NAMES, type ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import type {
  IntrospectionType,
  TypeRef,
} from "@/modules/data/data-gateway/utils/generate-preview-queries";
import {
  buildTypeMap,
  findItemType,
  objectFields,
  readSchema,
} from "@/modules/data/data-gateway/utils/data-tab-selection";

export type PublishedRecordShape =
  | { status: "unavailable" }
  | { status: "not-on-gateway" }
  | {
      status: "ok";
      itemTypeName: string;
      /** Fields an update may set, in published order, without the read-only base fields. */
      editable: ShapeField[];
      /** Item type fields that are not editable; shown read-only. */
      readOnly: string[];
      /** Every top-level field name of the item type. */
      selectable: string[];
      /** Item type fields whose type is DateTime, so read-only values can be shown as dates. */
      dateTimeFields: string[];
    };

const UNAVAILABLE = { status: "unavailable" } as const;

/** Same cap as `entity-shape.ts`. */
const MAX_DEPTH = 30;

/** Scalars kept by name; any other scalar (ID, custom) is edited as a String. */
const KNOWN_SCALARS: ReadonlySet<string> = new Set([
  "String",
  "Int",
  "Float",
  "Boolean",
  "DateTime",
  "GeoJson",
]);

type InputField = { name: string; type: TypeRef };

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

function inputFieldsOf(type: IntrospectionType | undefined): InputField[] | null {
  if (type?.kind !== "INPUT_OBJECT" || !Array.isArray(type.inputFields)) return null;
  return (type.inputFields as unknown[])
    .filter((field) => isRecord(field) && typeof field.name === "string" && isRecord(field.type))
    .map((field) => field as InputField);
}

/** Unwraps NON_NULL, notes an outer LIST, and returns the named type underneath. */
function unwrap(typeRef: TypeRef): { name: string | null; isArray: boolean } {
  let ref: TypeRef | null = typeRef;
  let isArray = false;
  let seenList = false;
  while (ref && (ref.kind === "NON_NULL" || ref.kind === "LIST")) {
    if (ref.kind === "LIST" && !seenList) {
      isArray = true;
      seenList = true;
    }
    ref = isRecord(ref.ofType) ? ref.ofType : null;
  }
  return { name: ref && typeof ref.name === "string" ? ref.name : null, isArray };
}

function toShapeField(
  field: InputField,
  typeMap: Map<string, IntrospectionType>,
  path: ReadonlySet<string>,
  depth: number,
): ShapeField {
  const { name: typeName, isArray } = unwrap(field.type);
  const shape: ShapeField = { name: field.name, type: "String", isArray, isBase: false };
  const named = typeName ? typeMap.get(typeName) : undefined;
  if (!typeName || !named) return shape;

  if (named.kind === "SCALAR") {
    if (KNOWN_SCALARS.has(typeName)) shape.type = typeName;
    return shape;
  }
  if (named.kind === "ENUM") {
    shape.type = "Enum";
    shape.enumValues = (Array.isArray(named.enumValues) ? named.enumValues : [])
      .map((value) => (isRecord(value) ? value.name : undefined))
      .filter((value): value is string => typeof value === "string");
    return shape;
  }
  if (named.kind === "INPUT_OBJECT") {
    shape.type = typeName;
    // A cycle or the depth cap leaves the children out, as `entity-shape.ts` does.
    if (path.has(typeName) || depth >= MAX_DEPTH) return shape;
    const children = inputFieldsOf(named) ?? [];
    shape.children = children.map((child) =>
      toShapeField(child, typeMap, new Set(path).add(typeName), depth + 1),
    );
  }
  return shape;
}

type PublishedItemType =
  | { status: "unavailable" }
  | { status: "not-on-gateway" }
  | {
      status: "ok";
      typeMap: Map<string, IntrospectionType>;
      itemType: NonNullable<ReturnType<typeof findItemType>>;
    };

/** The schema's published item type, found through its `get<Schema>s` list query. */
function publishedItemType(rawIntrospection: unknown, schemaName: string): PublishedItemType {
  const schema = readSchema(rawIntrospection);
  if (!schema || !schemaName) return UNAVAILABLE;

  const typeMap = buildTypeMap(schema.types);
  const queryFields = objectFields(typeMap.get(schema.queryTypeName));
  if (!queryFields) return UNAVAILABLE;
  const listField = queryFields.find((field) => field.name === `get${schemaName}s`);
  if (!listField) return { status: "not-on-gateway" };

  const itemType = findItemType(listField, typeMap);
  return itemType ? { status: "ok", typeMap, itemType } : UNAVAILABLE;
}

function resolve(rawIntrospection: unknown, schemaName: string): PublishedRecordShape {
  const published = publishedItemType(rawIntrospection, schemaName);
  if (published.status !== "ok") return published;
  const { typeMap } = published;
  const { itemTypeName, itemFields } = published.itemType;

  const updateInput = inputFieldsOf(typeMap.get(`${itemTypeName}UpdateInput`));
  if (!updateInput) return UNAVAILABLE;

  const editable = updateInput
    .filter((field) => !readonlyPropertyNames.includes(field.name))
    .map((field) => toShapeField(field, typeMap, new Set([itemTypeName]), 1));
  const editableNames = new Set(editable.map((field) => field.name));
  const selectable = itemFields.map((field) => field.name);

  return {
    status: "ok",
    itemTypeName,
    editable,
    readOnly: selectable.filter((name) => !editableNames.has(name)),
    selectable,
    dateTimeFields: itemFields
      .filter((field) => isRecord(field.type) && unwrap(field.type).name === "DateTime")
      .map((field) => field.name),
  };
}

/** Pure and never throws: any exception while reading the introspection gives `unavailable`. */
export function resolvePublishedRecordShape(
  rawIntrospection: unknown,
  schemaName: string,
): PublishedRecordShape {
  try {
    return resolve(rawIntrospection, schemaName);
  } catch {
    return UNAVAILABLE;
  }
}

/** The fields an insert may set, as the published `<ItemType>InsertInput` lists them (data import sample, #386). */
export type InsertableFields =
  { status: "unavailable" } | { status: "not-on-gateway" } | { status: "ok"; fields: ShapeField[] };

function resolveInsertable(rawIntrospection: unknown, schemaName: string): InsertableFields {
  const published = publishedItemType(rawIntrospection, schemaName);
  if (published.status !== "ok") return published;
  const { typeMap } = published;
  const { itemTypeName } = published.itemType;
  const insertInput = inputFieldsOf(typeMap.get(`${itemTypeName}InsertInput`));
  if (!insertInput) return UNAVAILABLE;

  return {
    status: "ok",
    fields: insertInput
      .filter((field) => !BASE_FIELD_NAMES.has(field.name))
      .map((field) => toShapeField(field, typeMap, new Set([itemTypeName]), 1)),
  };
}

/**
 * The published insert fields of a schema, in published order and without the base entity's fields. Pure and never
 * throws: any exception while reading the introspection gives `unavailable`.
 */
export function resolveInsertableFields(
  rawIntrospection: unknown,
  schemaName: string,
): InsertableFields {
  try {
    return resolveInsertable(rawIntrospection, schemaName);
  } catch {
    return UNAVAILABLE;
  }
}
