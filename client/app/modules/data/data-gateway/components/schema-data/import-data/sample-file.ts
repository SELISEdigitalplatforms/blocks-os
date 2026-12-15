import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import { isScalarType } from "@/modules/data/data-gateway/rest/entity-shape";
import { sampleValue } from "@/modules/data/data-gateway/rest/sample-values";
import { resolveInsertableFields } from "@/modules/data/data-gateway/utils/published-record-shape";

/** Records in the sample file; two, so every field shows two different values (H5). */
export const SAMPLE_RECORD_COUNT = 2;

export type SampleFile = { fileName: string; text: string };

/** Why no sample can be built: the introspection is still loading, or it can't be read for this schema. */
export type SampleUnavailable = "loading" | "unavailable";

const isDto = (field: ShapeField): boolean => !isScalarType(field.type);

/** One field's value for record `index`; DTO fields leave out the reference fields at their own paths. */
function valueFor(
  field: ShapeField,
  path: string,
  referencePaths: ReadonlySet<string>,
  index: number,
): unknown {
  if (!isDto(field)) return sampleValue(field, index);
  const element = objectFor(field.children ?? [], path, referencePaths, index);
  return field.isArray ? [element] : element;
}

function objectFor(
  fields: readonly ShapeField[],
  parentPath: string,
  referencePaths: ReadonlySet<string>,
  index: number,
): Record<string, unknown> {
  const record: Record<string, unknown> = {};
  for (const field of fields) {
    const path = parentPath ? `${parentPath}.${field.name}` : field.name;
    if (referencePaths.has(path)) continue;
    record[field.name] = valueFor(field, path, referencePaths, index);
  }
  return record;
}

/**
 * The sample records (§6.6): the insert fields in published order without reference fields (at their path, top-level or
 * inside a DTO), each record with its own values, then `"Tags": []` last. PII fields are included.
 */
export function buildSampleRecords(
  fields: readonly ShapeField[],
  referencePaths: ReadonlySet<string>,
): Record<string, unknown>[] {
  return Array.from({ length: SAMPLE_RECORD_COUNT }, (_, i) => ({
    ...objectFor(fields, "", referencePaths, i + 1),
    Tags: [],
  }));
}

/**
 * The sample file of a schema from the published introspection, built in the browser without any request (H4), or why
 * it can't be built.
 */
export function buildSampleFile(
  rawIntrospection: unknown,
  introspectionPending: boolean,
  schemaName: string,
  referencePaths: ReadonlySet<string>,
): SampleFile | SampleUnavailable {
  const insertable = resolveInsertableFields(rawIntrospection, schemaName);
  if (insertable.status !== "ok") return introspectionPending ? "loading" : "unavailable";
  const records = buildSampleRecords(insertable.fields, referencePaths);
  return { fileName: `${schemaName}_sample.json`, text: `${JSON.stringify(records, null, 2)}\n` };
}

/** Saves the sample through a temporary object URL; nothing is sent or stored. */
export function downloadSampleFile(sample: SampleFile): void {
  const blob = new Blob([sample.text], { type: "application/json" });
  const url = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = url;
  link.download = sample.fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  // Revoked after the click has been handled, so no browser cancels the download.
  setTimeout(() => URL.revokeObjectURL(url), 0);
}
