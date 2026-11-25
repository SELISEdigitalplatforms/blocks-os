import type {
  IField,
  ISchemaDetails,
} from "@/modules/data/data-gateway/models/data-service";

/** One line of the export warning: a selected schema and a schema it uses that is not selected. */
export interface ISchemaReference {
  schema: string;
  referenced: string;
}

/** Ordinal order, the order the server writes schema names in. */
export const compareSchemaNames = (a: string, b: string): number => {
  if (a < b) return -1;
  return a > b ? 1 : 0;
};

const nameKey = (name: string | undefined): string => (name ?? "").trim().toLowerCase();

/** The project's schemas by lower-case name, as `findChildSchemaByType` matches a field type. */
const indexByName = (schemas: readonly ISchemaDetails[]): Map<string, ISchemaDetails> => {
  const byName = new Map<string, ISchemaDetails>();
  for (const schema of schemas) {
    const key = nameKey(schema.schemaName);
    if (key && !byName.has(key)) byName.set(key, schema);
  }
  return byName;
};

const collectFieldTypes = (fields: readonly IField[] | undefined, into: Set<string>): void => {
  for (const field of fields ?? []) {
    const key = nameKey(field.type);
    if (key) into.add(key);
    collectFieldTypes(field.fields, into);
  }
};

/**
 * Names of the schemas that `schema` uses as a nested field type, at any depth (D33: nested types only;
 * Reference / NotExistsIn validation rules are not read). Types that name no schema of the project, such
 * as `String`, and the schema itself are left out. Sorted.
 */
const referencedNames = (
  schema: ISchemaDetails,
  byName: ReadonlyMap<string, ISchemaDetails>,
): string[] => {
  const types = new Set<string>();
  collectFieldTypes(schema.fields, types);
  const self = nameKey(schema.schemaName);
  const names = new Set<string>();
  for (const type of types) {
    const target = byName.get(type);
    if (target && type !== self) names.add(target.schemaName);
  }
  return [...names].sort(compareSchemaNames);
};

export const getReferencedSchemaNames = (
  schema: ISchemaDetails,
  schemas: readonly ISchemaDetails[],
): string[] => referencedNames(schema, indexByName(schemas));

/** Every (selected schema, referenced schema that is not selected) pair, sorted by both names. */
export const findMissingReferences = (
  selectedNames: ReadonlySet<string>,
  schemas: readonly ISchemaDetails[],
): ISchemaReference[] => {
  const byName = indexByName(schemas);
  const missing: ISchemaReference[] = [];
  for (const name of [...selectedNames].sort(compareSchemaNames)) {
    const schema = byName.get(nameKey(name));
    if (!schema) continue;
    for (const referenced of referencedNames(schema, byName)) {
      if (!selectedNames.has(referenced)) missing.push({ schema: name, referenced });
    }
  }
  return missing;
};

/** The selection plus every schema it references, and theirs in turn ("Add referenced schemas"). */
export const addReferencedSchemas = (
  selectedNames: ReadonlySet<string>,
  schemas: readonly ISchemaDetails[],
): Set<string> => {
  const byName = indexByName(schemas);
  const result = new Set(selectedNames);
  const queue = [...selectedNames];
  while (queue.length > 0) {
    const schema = byName.get(nameKey(queue.shift()));
    if (!schema) continue;
    for (const referenced of referencedNames(schema, byName)) {
      if (!result.has(referenced)) {
        result.add(referenced);
        queue.push(referenced);
      }
    }
  }
  return result;
};
