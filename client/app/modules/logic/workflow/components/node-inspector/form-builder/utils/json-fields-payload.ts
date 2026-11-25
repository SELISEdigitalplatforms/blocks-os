import type {
  JsonFieldGroup,
  JsonFieldRow,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";

/**
 * A `json-fields` block is saved as one JSON template text: the request body exactly as the block shows
 * it. Text values are JSON strings (an expression in them is filled in as text). A list, switch or number
 * row in `fx` mode is written as its bare `{{ … }}` token, outside quotes, so the server fills it in as a
 * typed JSON value (a list stays a list). See the server's `ResolveJsonTemplate`.
 */

export const isFieldGroup = (item: JsonFieldRow | JsonFieldGroup): item is JsonFieldGroup =>
  "group" in item && Array.isArray(item.rows);

/** Where a row's value sits in the payload: `key`, or `group.key` for a row in a group. */
export const rowPath = (row: JsonFieldRow, group?: JsonFieldGroup) => (group ? `${group.group}.${row.key}` : row.key);

/** Every row of the block with its payload path, in display order. */
export const flattenRows = (items: Array<JsonFieldRow | JsonFieldGroup>): Array<{ path: string; row: JsonFieldRow }> =>
  items.flatMap((item) =>
    isFieldGroup(item)
      ? item.rows.map((row) => ({ path: rowPath(row, item), row }))
      : [{ path: rowPath(item), row: item }],
  );

const isPlainObject = (value: unknown): value is Record<string, unknown> =>
  !!value && typeof value === "object" && !Array.isArray(value);

export const getPathValue = (values: Record<string, unknown>, path: string): unknown => {
  let current: unknown = values;
  for (const part of path.split(".")) {
    if (!isPlainObject(current)) return undefined;
    current = current[part];
  }
  return current;
};

/** A copy of `values` with `path` set; objects on the way are copied, never mutated. */
export const setPathValue = (
  values: Record<string, unknown>,
  path: string,
  value: unknown,
): Record<string, unknown> => {
  const [head, ...rest] = path.split(".");
  if (rest.length === 0) return { ...values, [head]: value };
  const child = isPlainObject(values[head]) ? (values[head] as Record<string, unknown>) : {};
  return { ...values, [head]: setPathValue(child, rest.join("."), value) };
};

/** Same token shape as the server: `{{`, one or more characters that are not braces, `}}`. */
const EXPRESSION_TOKEN = /\{\{[^{}]+\}\}/y;
const WHOLE_EXPRESSION = /^\{\{[^{}]+\}\}$/;

/**
 * Reads a saved payload. A bare `{{ … }}` token outside a string reads as that text, which a list,
 * switch or number row shows as its `fx` expression. Blank, unreadable or non-object text reads as `{}`,
 * so the rows show their defaults.
 */
export const parseJsonFieldsPayload = (text: unknown): Record<string, unknown> => {
  if (typeof text !== "string" || text.trim() === "") return {};
  let json = "";
  let inString = false;
  let i = 0;
  while (i < text.length) {
    const c = text[i];
    if (!inString && c === "{") {
      EXPRESSION_TOKEN.lastIndex = i;
      const match = EXPRESSION_TOKEN.exec(text);
      if (match) {
        json += JSON.stringify(match[0]);
        i += match[0].length;
        continue;
      }
    }
    json += c;
    if (inString && c === "\\" && i + 1 < text.length) {
      json += text[i + 1];
      i += 2;
      continue;
    }
    if (c === '"') inString = !inString;
    i++;
  }
  try {
    const parsed: unknown = JSON.parse(json);
    return isPlainObject(parsed) ? parsed : {};
  } catch {
    return {};
  }
};

/** One row's value as template text, `indent` being the indentation of its line. */
const rowValueText = (row: JsonFieldRow, value: unknown, indent: string): string => {
  const shown = value === undefined || value === null ? row.defaultValue : value;
  if (row.kind === "text" || row.kind === "enum") {
    return JSON.stringify(typeof shown === "string" ? shown : String(shown ?? ""));
  }
  if (typeof shown === "string") {
    // An fx expression: bare when it is one token, so it fills in typed; otherwise a string IAM rejects.
    const trimmed = shown.trim();
    return WHOLE_EXPRESSION.test(trimmed) ? trimmed : JSON.stringify(shown);
  }
  if (Array.isArray(shown)) {
    if (shown.length === 0) return "[]";
    const inner = `${indent}  `;
    return `[\n${shown.map((entry) => `${inner}${JSON.stringify(String(entry))}`).join(",\n")}\n${indent}]`;
  }
  return JSON.stringify(shown);
};

/**
 * The payload text for these rows: every row in display order with its value (or its default), groups
 * nested, two-space indented. Keys the rows don't know are dropped.
 */
export const buildJsonFieldsPayload = (
  items: Array<JsonFieldRow | JsonFieldGroup>,
  values: Record<string, unknown>,
): string => {
  const line = (key: string, valueText: string, indent: string) => `${indent}${JSON.stringify(key)}: ${valueText}`;
  const lines = items.map((item) => {
    if (!isFieldGroup(item)) return line(item.key, rowValueText(item, values[item.key], "  "), "  ");
    const groupValues = getPathValue(values, item.group);
    const inner = item.rows.map((row) =>
      line(row.key, rowValueText(row, isPlainObject(groupValues) ? groupValues[row.key] : undefined, "    "), "    "),
    );
    return line(item.group, inner.length > 0 ? `{\n${inner.join(",\n")}\n  }` : "{}", "  ");
  });
  return lines.length > 0 ? `{\n${lines.join(",\n")}\n}` : "{}";
};
