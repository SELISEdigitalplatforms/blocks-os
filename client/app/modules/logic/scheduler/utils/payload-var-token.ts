/**
 * `{{$VAR.name}}` tokens in a schedule's JSON payload. The server resolves a token only inside a JSON
 * string value, so a token must always sit between double quotes: `"key": "{{$VAR.name}}"`.
 */

// Same grammar as `lib/var-token.ts`, anchored at the scan position.
const VAR_TOKEN_AT = /\{\{\$VAR\.[A-Za-z0-9._:-]+\}\}/y;

/** Whether `offset` in `text` falls inside a JSON string literal (between its quotes). */
export const isInsideJsonString = (text: string, offset: number): boolean => {
  let inString = false;
  for (let i = 0; i < offset && i < text.length; i++) {
    const char = text[i];
    if (inString && char === "\\") {
      i++;
      continue;
    }
    if (char === '"') inString = !inString;
  }
  return inString;
};

/** The text to insert for a picked token: as is inside a string, wrapped in quotes anywhere else. */
export const payloadTokenInsert = (text: string, offset: number, token: string): string =>
  isInsideJsonString(text, offset) ? token : `"${token}"`;

/** `text` with every token that sits outside a JSON string wrapped in double quotes. */
export const quoteBareVarTokens = (text: string): string => {
  let out = "";
  let inString = false;
  let i = 0;
  while (i < text.length) {
    const char = text[i];
    if (inString) {
      out += char;
      if (char === "\\" && i + 1 < text.length) {
        out += text[i + 1];
        i += 2;
        continue;
      }
      if (char === '"') inString = false;
      i++;
      continue;
    }
    VAR_TOKEN_AT.lastIndex = i;
    const match = VAR_TOKEN_AT.exec(text);
    if (match) {
      out += `"${match[0]}"`;
      i += match[0].length;
      continue;
    }
    if (char === '"') inString = true;
    out += char;
    i++;
  }
  return out;
};

const parses = (text: string) => {
  try {
    JSON.parse(text);
    return true;
  } catch {
    return false;
  }
};

/**
 * Why a payload is rejected: `null` when it is empty or valid JSON, `"bare-token"` when the only problem
 * is a `{{$VAR.name}}` written outside quotes, otherwise `"invalid-json"`.
 */
export const payloadJsonError = (text: string): null | "bare-token" | "invalid-json" => {
  if (!text.trim() || parses(text)) return null;
  const quoted = quoteBareVarTokens(text);
  return quoted !== text && parses(quoted) ? "bare-token" : "invalid-json";
};
