import type { IField, ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";

export type ShapeField = {
  name: string;
  type: string;
  isArray: boolean;
  enumValues?: string[];
  isBase: boolean;
  children?: ShapeField[];
};

export type EntityShape = { name: string; fields: ShapeField[] };

type SchemaLike = Pick<ISchemaDetails, "schemaName" | "fields"> &
  Partial<Pick<ISchemaDetails, "schemaType">>;

/** `schemaType` of an Entity schema (2 is a DTO). */
const ENTITY_SCHEMA_TYPE = 1;

/**
 * The properties of the server's base entity (`GraphQlBaseEntity`), which every schema carries. The gateway sets or
 * guards them itself and refuses them in a write body, except Tags, OrganizationId, Language and (on insert) ItemId, so
 * record templates leave them all out and add Tags on their own.
 */
export const BASE_FIELD_NAMES: ReadonlySet<string> = new Set([
  "ItemId",
  "CreatedDate",
  "CreatedBy",
  "LastUpdatedDate",
  "LastUpdatedBy",
  "IsDeleted",
  "DeletedDate",
  "OrganizationId",
  "Tags",
  "Language",
  // Per-record access lists (OperationAccess objects).
  "Create",
  "Read",
  "Update",
  "Delete",
]);

const MAX_DEPTH = 30;

const SCALAR_TYPES: ReadonlySet<string> = new Set([
  "string",
  "int",
  "integer",
  "long",
  "float",
  "boolean",
  "datetime",
  "enum",
  "geojson",
]);

export function isScalarType(type: string): boolean {
  return SCALAR_TYPES.has(type.toLowerCase());
}

function buildFields(
  fields: IField[],
  schemasByName: Map<string, SchemaLike>,
  path: ReadonlySet<string>,
  depth: number,
): ShapeField[] {
  return fields.map((f) => {
    const shape: ShapeField = {
      name: f.name,
      type: f.type,
      isArray: f.isArray,
      isBase: BASE_FIELD_NAMES.has(f.name),
    };
    if (f.enumValues) shape.enumValues = [...f.enumValues];

    if (isScalarType(f.type)) return shape;

    const dto = schemasByName.get(f.type);
    const inline = f.fields?.length ? f.fields : undefined;
    if (!dto && !inline) {
      // An unknown type is treated as a scalar String.
      shape.type = "String";
      return shape;
    }
    if (depth >= MAX_DEPTH) return shape;

    // A DTO schema wins over inline fields; only DTO names can cycle.
    if (dto) {
      if (path.has(f.type)) return shape;
      shape.children = buildFields(dto.fields, schemasByName, new Set(path).add(f.type), depth + 1);
    } else if (inline) {
      shape.children = buildFields(inline, schemasByName, path, depth + 1);
    }
    return shape;
  });
}

/**
 * Mirrors the schema service's inner entries (`SchemaDefinitionReferenceHelper.GetSchemaDefinitionReferenceFieldsAsync`):
 * one per scalar field below an object field whose type is a known schema, three levels deep at most and with no
 * cycle check, plus Roles, UserIds and Permissions under each base access list of type OperationAccess. Keyed by full
 * path, as the service dedupes them.
 */
const INNER_SCALAR_TYPES: ReadonlySet<string> = new Set([
  "String",
  "Int",
  "Float",
  "Boolean",
  "DateTime",
  "Enum",
  "GeoJson",
  "Json",
]);
const INNER_MAX_LEVEL = 3;
const ACCESS_LIST_NAMES: ReadonlySet<string> = new Set(["Create", "Read", "Update", "Delete"]);
const ACCESS_LIST_ITEM_NAMES: readonly string[] = ["Roles", "UserIds", "Permissions"];

interface IInnerContext {
  schemasByName: Map<string, SchemaLike>;
  /** A referenced schema's fields without its own inner entries; null while being worked out (a cycle). */
  realFields: Map<string, readonly IField[] | null>;
}

function collectInnerPaths(
  fields: readonly IField[],
  ctx: IInnerContext,
  parentPath: string,
  level: number,
  into: Set<string>,
) {
  if (level > INNER_MAX_LEVEL) return;
  for (const field of fields) {
    const path = parentPath ? `${parentPath}.${field.name}` : field.name;
    if (INNER_SCALAR_TYPES.has(field.type)) {
      if (parentPath) into.add(path);
      continue;
    }
    const ref = ctx.schemasByName.get(field.type);
    if (ref) collectInnerPaths(realFieldsOf(ref, ctx), ctx, path, level + 1, into);
    else if (!parentPath && ACCESS_LIST_NAMES.has(field.name) && field.type === "OperationAccess")
      ACCESS_LIST_ITEM_NAMES.forEach((item) => into.add(`${path}.${item}`));
  }
}

/**
 * The fields the service recurses into for a field of this type. A referenced entity's list fields also carry its own
 * flattened inner entries, which the service does not have; a DTO has none. Inside a cycle the list fields are used.
 */
function realFieldsOf(schema: SchemaLike, ctx: IInnerContext): readonly IField[] {
  if (schema.schemaType !== ENTITY_SCHEMA_TYPE) return schema.fields;
  const known = ctx.realFields.get(schema.schemaName);
  if (known !== undefined) return known ?? schema.fields;
  ctx.realFields.set(schema.schemaName, null);
  const flags = innerEntryFlags(schema.fields, ctx);
  const real = schema.fields.filter((_, i) => !flags[i]);
  ctx.realFields.set(schema.schemaName, real);
  return real;
}

const countName = (counts: Map<string, number>, name: string) =>
  counts.set(name, (counts.get(name) ?? 0) + 1);

/**
 * Which of a schema list's top-level fields are inner entries. The list sends each inner entry (`Read.Roles`,
 * `Address.City`) as a top-level field named by its last segment (`Roles`, `City`); the gateway's write model leaves
 * them out and answers "Unknown field". The list does not mark them, so they are counted; a name listed more often
 * than that is also a real field, and its first entries (the service lists real fields first) stay real.
 */
function innerEntryFlags(fields: readonly IField[], ctx: IInnerContext): boolean[] {
  const paths = new Set<string>();
  collectInnerPaths(fields, ctx, "", 0, paths);
  const inner = new Map<string, number>();
  paths.forEach((path) => countName(inner, path.slice(path.lastIndexOf(".") + 1)));
  const listed = new Map<string, number>();
  fields.forEach((f) => countName(listed, f.name));

  const kept = new Map<string, number>();
  return fields.map((f) => {
    const real = (listed.get(f.name) ?? 0) - (inner.get(f.name) ?? 0);
    const seen = kept.get(f.name) ?? 0;
    if (seen < real) {
      kept.set(f.name, seen + 1);
      return false;
    }
    return inner.has(f.name);
  });
}

/**
 * `fromSchemaList`: the fields come from the schema list, which also lists the inner entries flat (see
 * innerEntryFlags). The schema details nest them under their object field instead, so they need no marking.
 */
export function buildEntityShape(
  schema: SchemaLike,
  allSchemas: SchemaLike[],
  { fromSchemaList = false }: { fromSchemaList?: boolean } = {},
): EntityShape {
  const schemasByName = new Map(allSchemas.map((s) => [s.schemaName, s]));
  const fields = buildFields(schema.fields, schemasByName, new Set([schema.schemaName]), 1);
  if (!fromSchemaList) return { name: schema.schemaName, fields };
  const flags = innerEntryFlags(schema.fields, { schemasByName, realFields: new Map() });
  return {
    name: schema.schemaName,
    // Top level only: inside an object field these names are that object's own fields.
    fields: fields.map((f, i) => (flags[i] ? { ...f, isBase: true } : f)),
  };
}
