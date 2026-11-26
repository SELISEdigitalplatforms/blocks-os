import type { ISchemaImportChange } from "@/modules/data/data-gateway/models/schema-import-export-notification";
import {
  formatJson,
  isJsonContainer,
} from "@/modules/data/data-gateway/components/import-schema/json-text";

const hasLineBreak = (text: string | null) => text !== null && /[\n\r]/.test(text);

/**
 * A changed value shown as an editor diff instead of inline (spec #132 §6.3): either side is multi-line text or a
 * JSON object or array. Every other changed value is a short scalar and stays in `ImportValuePair`.
 */
export const isDiffChange = (change: ISchemaImportChange): boolean =>
  change.kind === "changed" &&
  (hasLineBreak(change.mine) ||
    hasLineBreak(change.incoming) ||
    isJsonContainer(change.mine) ||
    isJsonContainer(change.incoming));

/** One side of a diff: a JSON container pretty-printed, other text as it is, null as the text `null`. */
const sideText = (value: string | null): string => {
  if (value === null) return "null";
  return (isJsonContainer(value) ? formatJson(value) : null) ?? value;
};

/** The two texts and the language of a diff-type change. */
export const changeDiffTexts = (
  mine: string | null,
  incoming: string | null,
): { original: string; modified: string; language: "json" | "plaintext" } => ({
  original: sideText(mine),
  modified: sideText(incoming),
  language: isJsonContainer(mine) || isJsonContainer(incoming) ? "json" : "plaintext",
});

/** The Compare JSON texts of a row: each side pretty-printed, or as received if it is not valid JSON. */
export const compareJsonTexts = (currentJson: string, incomingJson: string) => ({
  original: formatJson(currentJson) ?? currentJson,
  modified: formatJson(incomingJson) ?? incomingJson,
});
