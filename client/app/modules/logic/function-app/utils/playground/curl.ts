/** "Import from curl": a pasted curl command becomes a request draft. Sign-in data (Authorization, Cookie, user:password) is never imported. */
import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, FUNCTION_CALL_PREFIX } from "@/modules/logic/function-app/constants/function-app.constant";
import { HTTP_METHODS, localId, splitAddress, withoutSecrets, type BodyMode, type IKeyValue, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

export const MAX_CURL_CHARS = 1_000_000;

export type CurlError = "empty" | "notCurl" | "noUrl" | "badMethod" | "unclosedQuote" | "tooLong";

export type CurlImport = { ok: true; patch: Partial<IRequestDraft>; removed: string[] } | { ok: false; error: CurlError };

const ESCAPES: Record<string, string> = { n: "\n", t: "\t", r: "\r", "\\": "\\", "'": "'", '"': '"' };
const DOUBLE_QUOTE_ESCAPES = new Set(['"', "\\", "$", "`"]);
const SECRET_HEADERS = new Set(["authorization", "proxy-authorization", "cookie", "set-cookie", "x-blocks-key"]);
const SHELL_SPACE = new Set([" ", "\t", "\n", "\r"]);

/** Options that take a value and do not matter for the request: the value must not be read as the address. */
const IGNORED_WITH_VALUE = new Set([
  "-o", "-A", "-e", "-m", "-w", "-T", "-x", "-E", "--output", "--user-agent", "--referer", "--max-time", "--connect-timeout",
  "--proxy", "--cacert", "--cert", "--key", "--resolve", "--retry", "--write-out", "--upload-file",
]);
const DATA_OPTIONS = new Set(["-d", "--data", "--data-raw", "--data-binary", "--data-ascii", "--data-urlencode"]);

/** One piece of a word at `at`: a quoted part, an escaped character or a plain character. `null` when a quote is not closed. */
const readPiece = (text: string, at: number): { value: string; end: number } | null => {
  const char = text[at];
  if (char === "'" || (char === "$" && text[at + 1] === "'")) {
    const ansi = char === "$";
    const from = at + (ansi ? 2 : 1);
    const end = findSingleQuoteEnd(text, from, ansi);
    if (end < 0) return null;
    const raw = text.slice(from, end);
    return { value: ansi ? raw.replaceAll(/\\(.)/gs, (_, next: string) => ESCAPES[next] ?? `\\${next}`) : raw, end: end + 1 };
  }
  if (char === '"') {
    const quoted = readDoubleQuoted(text, at + 1);
    return quoted && { value: quoted.value, end: quoted.end + 1 };
  }
  if (char === "\\" && at + 1 < text.length) return { value: text[at + 1], end: at + 2 };
  return { value: char, end: at + 1 };
};

/** Splits a shell command into words: quotes, `$'…'`, backslashes and line continuations. `null` when a quote is not closed. */
export const shellWords = (input: string): string[] | null => {
  const text = input.replaceAll(/\\\r?\n/g, " ");
  const words: string[] = [];
  let at = 0;
  while (at < text.length) {
    if (SHELL_SPACE.has(text[at])) {
      at += 1;
      continue;
    }
    let word = "";
    while (at < text.length && !SHELL_SPACE.has(text[at])) {
      const piece = readPiece(text, at);
      if (!piece) return null;
      word += piece.value;
      at = piece.end;
    }
    words.push(word);
  }
  return words;
};

/** The index of the closing `'`; inside `$'…'` a `\'` does not close it. */
const findSingleQuoteEnd = (text: string, from: number, ansi: boolean) => {
  for (let at = from; at < text.length; at += 1) {
    if (ansi && text[at] === "\\") at += 1;
    else if (text[at] === "'") return at;
  }
  return -1;
};

const readDoubleQuoted = (text: string, from: number): { value: string; end: number } | null => {
  let value = "";
  for (let at = from; at < text.length; at += 1) {
    const char = text[at];
    if (char === '"') return { value, end: at };
    if (char === "\\" && DOUBLE_QUOTE_ESCAPES.has(text[at + 1] ?? "")) {
      value += text[at + 1];
      at += 1;
    } else value += char;
  }
  return null;
};

interface IParsed {
  url: string;
  method: string | null;
  headers: string[];
  data: string[];
  form: string[];
  head: boolean;
  removed: string[];
}

/** Splits `-XPOST`, `-H'a: b'` and `--header=a:b` into option and value. */
const splitOption = (word: string): [string, string | null] => {
  if (word.startsWith("--")) {
    const eq = word.indexOf("=");
    return eq < 0 ? [word, null] : [word.slice(0, eq), word.slice(eq + 1)];
  }
  return word.length > 2 ? [word.slice(0, 2), word.slice(2)] : [word, null];
};

const OPTIONS_WITH_VALUE = new Set([
  "-X", "--request", "-H", "--header", "--url", "-u", "--user", "-b", "--cookie", "-F", "--form", ...DATA_OPTIONS, ...IGNORED_WITH_VALUE,
]);

const readOptions = (words: string[]): IParsed => {
  const parsed: IParsed = { url: "", method: null, headers: [], data: [], form: [], head: false, removed: [] };
  for (let index = 1; index < words.length; index += 1) {
    const word = words[index];
    if (!word.startsWith("-") || word === "-") {
      if (!parsed.url) parsed.url = word;
      continue;
    }
    const [option, attached] = splitOption(word);
    if (!OPTIONS_WITH_VALUE.has(option)) {
      if (option === "-I" || option === "--head") parsed.head = true;
      continue;
    }
    let value = attached;
    if (value === null) {
      index += 1;
      value = words[index] ?? "";
    }
    applyOption(parsed, option, value);
  }
  return parsed;
};

const applyOption = (parsed: IParsed, option: string, value: string) => {
  if (option === "-X" || option === "--request") parsed.method = value.toUpperCase();
  else if (option === "-H" || option === "--header") parsed.headers.push(value);
  else if (option === "--url") parsed.url = value;
  else if (option === "-u" || option === "--user") parsed.removed.push("user:password");
  else if (option === "-b" || option === "--cookie") parsed.removed.push("Cookie");
  else if (option === "-F" || option === "--form") parsed.form.push(value);
  else if (DATA_OPTIONS.has(option)) parsed.data.push(value);
};

/** The path (after `/api/fn`) and query of the address; the host is dropped, `{{variables}}` stay. */
const addressOfUrl = (url: string) => {
  // The host is a real one (`https://host`) or a variable (`{{base}}`).
  const withoutHost = url.replace(/^[a-z][a-z\d+.-]*:\/\/[^/?#]*/i, "").replace(/^\{\{[^}]*\}\}(?=[/?]|$)/, "");
  const withoutFragment = withoutHost.split("#")[0];
  const rooted = /^[/?]/.test(withoutFragment) ? withoutFragment : `/${withoutFragment}`;
  const address = rooted.startsWith("?") ? `/${rooted}` : rooted;
  return address === FUNCTION_CALL_PREFIX || address.startsWith(`${FUNCTION_CALL_PREFIX}/`) || address.startsWith(`${FUNCTION_CALL_PREFIX}?`)
    ? address.slice(FUNCTION_CALL_PREFIX.length) || "/"
    : address;
};

const headerRows = (lines: string[], removed: string[]): IKeyValue[] => {
  const rows: IKeyValue[] = [];
  for (const line of lines) {
    const colon = line.indexOf(":");
    if (colon <= 0) continue;
    const name = line.slice(0, colon).trim();
    const value = line.slice(colon + 1).trim();
    if (SECRET_HEADERS.has(name.toLowerCase())) {
      if (name.toLowerCase() !== "x-blocks-key") removed.push(name);
      continue;
    }
    rows.push({ id: localId("kv"), name, value, enabled: true });
  }
  const clean = withoutSecrets(rows);
  if (clean.length < rows.length) removed.push("Bearer");
  return clean;
};

const isJson = (text: string) => {
  try {
    JSON.parse(text);
    return true;
  } catch {
    return false;
  }
};

interface IBody {
  bodyMode: BodyMode;
  body: string;
  formFields: IKeyValue[];
}

const urlencodedRows = (text: string): IKeyValue[] =>
  [...new URLSearchParams(text).entries()].map(([name, value]) => ({ id: localId("kv"), name, value, enabled: true }));

const bodyOf = (parsed: IParsed, headers: IKeyValue[], removed: string[]): IBody => {
  const typeRow = headers.find((row) => row.name.toLowerCase() === "content-type");
  const type = typeRow?.value.toLowerCase() ?? "";
  if (parsed.form.length > 0) {
    const formFields = parsed.form.map((entry) => {
      const eq = entry.indexOf("=");
      const name = eq < 0 ? entry : entry.slice(0, eq);
      const value = eq < 0 ? "" : entry.slice(eq + 1);
      if (value.startsWith("@") || value.startsWith("<")) removed.push(tStatic(FUNCTION_APP_MODULE, "PG.CURL_FILE", { name: value.slice(1) }));
      return { id: localId("kv"), name, value: value.startsWith("@") || value.startsWith("<") ? "" : value, enabled: true };
    });
    return { bodyMode: "form", body: "", formFields: formFields.filter((row) => row.name.trim() !== "") };
  }
  const body = parsed.data.join("&");
  if (parsed.data.length === 0) return { bodyMode: "none", body: "", formFields: [] };
  if (type.startsWith("application/x-www-form-urlencoded")) {
    headers.splice(headers.indexOf(typeRow as IKeyValue), 1);
    return { bodyMode: "urlencoded", body: "", formFields: urlencodedRows(body) };
  }
  if (type === "application/json" || (!typeRow && isJson(body))) {
    if (typeRow) headers.splice(headers.indexOf(typeRow), 1);
    return { bodyMode: "json", body, formFields: [] };
  }
  return { bodyMode: "text", body, formFields: [] };
};

const defaultMethod = (head: boolean, hasData: boolean) => {
  if (head) return "HEAD";
  return hasData ? "POST" : "GET";
};

/** Reads a curl command: -X, -H, -d / --data / --data-raw / --data-binary, -F, --url or the plain address. */
export const parseCurl = (input: string): CurlImport => {
  if (input.length > MAX_CURL_CHARS) return { ok: false, error: "tooLong" };
  if (input.trim() === "") return { ok: false, error: "empty" };
  const words = shellWords(input.trim());
  if (!words) return { ok: false, error: "unclosedQuote" };
  if (words[0] !== "curl") return { ok: false, error: "notCurl" };
  const parsed = readOptions(words);
  if (!parsed.url) return { ok: false, error: "noUrl" };
  const hasData = parsed.data.length > 0 || parsed.form.length > 0;
  const method = parsed.method ?? defaultMethod(parsed.head, hasData);
  if (!(HTTP_METHODS as readonly string[]).includes(method)) return { ok: false, error: "badMethod" };
  const removed = [...parsed.removed];
  const headers = headerRows(parsed.headers, removed);
  const body = bodyOf(parsed, headers, removed);
  const { path, params } = splitAddress(addressOfUrl(parsed.url));
  return {
    ok: true,
    patch: { kind: "http", method, path, params: params ?? [], headers, ...body },
    removed: [...new Set(removed)],
  };
};
