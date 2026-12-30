import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";

export const SAMPLE_TEXT = "Sample text";
export const SAMPLE_DATE_TIME = "2026-11-03T10:00:00Z";

const DAY_MS = 24 * 60 * 60 * 1000;
const SAMPLE_LONGITUDE = 8.5417;
const SAMPLE_LATITUDE = 47.3769;

/** The DateTime sample of record `index` (1-based): one day apart, record 1 is SAMPLE_DATE_TIME. */
const dateTimeFor = (index: number): string =>
  new Date(Date.parse(SAMPLE_DATE_TIME) + (index - 1) * DAY_MS).toISOString().replace(".000Z", "Z");

/** Record `index`'s longitude: 0.001° apart, kept to 4 decimals so 8.5417 + 0.001 reads 8.5427. */
const longitudeFor = (index: number): number =>
  Number((SAMPLE_LONGITUDE + (index - 1) * 0.001).toFixed(4));

function enumSample(values: string[] | undefined, index: number | undefined): string {
  if (!values || values.length === 0) return SAMPLE_TEXT;
  return values[((index ?? 1) - 1) % values.length];
}

function elementSample(field: ShapeField, index?: number): unknown {
  switch (field.type.toLowerCase()) {
    case "string":
      return index === undefined ? SAMPLE_TEXT : `${SAMPLE_TEXT} ${index}`;
    case "int":
    case "integer":
    case "long":
      return index ?? 1;
    case "float":
      return (index ?? 1) + 0.5;
    case "boolean":
      return index === undefined || index % 2 === 1;
    case "datetime":
      return index === undefined ? SAMPLE_DATE_TIME : dateTimeFor(index);
    case "enum":
      return enumSample(field.enumValues, index);
    case "geojson":
      return {
        type: "Point",
        coordinates: [
          index === undefined ? SAMPLE_LONGITUDE : longitudeFor(index),
          SAMPLE_LATITUDE,
        ],
      };
    default:
      // A DTO: an object from its own fields; without children (cycle or depth limit) an empty object.
      return Object.fromEntries((field.children ?? []).map((c) => [c.name, sampleValue(c, index)]));
  }
}

/**
 * A typed sample value for a field; arrays give a one-item array of the element sample. Without `index` the values
 * are the REST playground's; with a 1-based record `index` each record gets its own values (data import sample).
 */
export function sampleValue(field: ShapeField, index?: number): unknown {
  const element = elementSample(field, index);
  return field.isArray ? [element] : element;
}
