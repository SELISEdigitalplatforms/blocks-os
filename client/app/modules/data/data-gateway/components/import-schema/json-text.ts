/**
 * Lossless JSON for the import review (spec #132 §6.4, A1). `JSON.parse` would round integers above 2^53, and a plain
 * re-indenter would keep the server's `\uXXXX` escapes unreadable, so values are parsed into a small tree that keeps
 * each number's source text and each object's key order, then printed with a 2-space indent.
 */
export type JsonValue =
  | { kind: "object"; entries: [string, JsonValue][] }
  | { kind: "array"; items: JsonValue[] }
  | { kind: "string"; value: string }
  | { kind: "number"; text: string }
  | { kind: "literal"; text: "true" | "false" | "null" };

const NUMBER = /-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?/y;
const LITERALS = ["true", "false", "null"] as const;
/** Deeper values are treated as not JSON, so neither parsing nor printing can run out of stack. */
export const MAX_JSON_DEPTH = 256;

class Parser {
  private index = 0;
  private depth = 0;

  constructor(private readonly text: string) {}

  parseDocument(): JsonValue {
    const value = this.parseValue();
    this.skipWhitespace();
    if (this.index !== this.text.length)
      throw new SyntaxError("Unexpected text after the JSON value");
    return value;
  }

  private skipWhitespace() {
    while (this.index < this.text.length && " \t\n\r".includes(this.text[this.index])) this.index++;
  }

  private expect(char: string) {
    if (this.text[this.index] !== char) throw new SyntaxError(`Expected ${char}`);
    this.index++;
  }

  private parseValue(): JsonValue {
    this.skipWhitespace();
    const char = this.text[this.index];
    if (char === "{") return this.parseObject();
    if (char === "[") return this.parseArray();
    if (char === '"') return { kind: "string", value: this.parseString() };
    const literal = LITERALS.find((word) => this.text.startsWith(word, this.index));
    if (literal) {
      this.index += literal.length;
      return { kind: "literal", text: literal };
    }
    NUMBER.lastIndex = this.index;
    const match = NUMBER.exec(this.text);
    if (!match) throw new SyntaxError("Unexpected token");
    this.index += match[0].length;
    return { kind: "number", text: match[0] };
  }

  private enter() {
    this.depth++;
    if (this.depth > MAX_JSON_DEPTH) throw new SyntaxError("Nested too deep");
  }

  private parseObject(): JsonValue {
    this.expect("{");
    this.enter();
    const entries: [string, JsonValue][] = [];
    this.skipWhitespace();
    if (this.text[this.index] === "}") {
      this.index++;
      this.depth--;
      return { kind: "object", entries };
    }
    for (;;) {
      this.skipWhitespace();
      const key = this.parseString();
      this.skipWhitespace();
      this.expect(":");
      entries.push([key, this.parseValue()]);
      this.skipWhitespace();
      if (this.text[this.index] === "}") {
        this.index++;
        this.depth--;
        return { kind: "object", entries };
      }
      this.expect(",");
    }
  }

  private parseArray(): JsonValue {
    this.expect("[");
    this.enter();
    const items: JsonValue[] = [];
    this.skipWhitespace();
    if (this.text[this.index] === "]") {
      this.index++;
      this.depth--;
      return { kind: "array", items };
    }
    for (;;) {
      items.push(this.parseValue());
      this.skipWhitespace();
      if (this.text[this.index] === "]") {
        this.index++;
        this.depth--;
        return { kind: "array", items };
      }
      this.expect(",");
    }
  }

  /** A string token; its escapes are decoded by the platform parser, which also rejects invalid ones. */
  private parseString(): string {
    this.expect('"');
    const start = this.index - 1;
    while (this.index < this.text.length) {
      const char = this.text[this.index];
      if (char === "\\") this.index += 2;
      else if (char === '"') {
        this.index++;
        return JSON.parse(this.text.slice(start, this.index)) as string;
      } else this.index++;
    }
    throw new SyntaxError("Unterminated string");
  }
}

/** The lossless tree of a JSON text, or null when it is not valid JSON. Never throws. */
export const parseJsonLossless = (text: string): JsonValue | null => {
  try {
    return new Parser(text).parseDocument();
  } catch {
    // Not JSON (plain text or malformed), or nested deeper than MAX_JSON_DEPTH: shown as plain text (C14).
    return null;
  }
};

const print = (value: JsonValue, indent: string): string => {
  switch (value.kind) {
    case "string":
      return JSON.stringify(value.value);
    case "number":
    case "literal":
      return value.text;
    case "array": {
      if (value.items.length === 0) return "[]";
      const inner = `${indent}  `;
      return `[\n${value.items.map((item) => inner + print(item, inner)).join(",\n")}\n${indent}]`;
    }
    case "object": {
      if (value.entries.length === 0) return "{}";
      const inner = `${indent}  `;
      const lines = value.entries.map(
        ([key, item]) => `${inner}${JSON.stringify(key)}: ${print(item, inner)}`,
      );
      return `{\n${lines.join(",\n")}\n${indent}}`;
    }
  }
};

/** Prints a parsed value with a 2-space indent: numbers byte for byte, keys in received order. */
export const printJson = (value: JsonValue): string => print(value, "");

/** The 2-space pretty form of a JSON text, or null when it is not valid JSON. */
export const formatJson = (text: string): string | null => {
  const value = parseJsonLossless(text);
  return value ? printJson(value) : null;
};

/** Whether the text is a JSON object or array. */
export const isJsonContainer = (text: string | null | undefined): boolean => {
  if (!text) return false;
  const trimmed = text.trim();
  if (!trimmed.startsWith("{") && !trimmed.startsWith("[")) return false;
  const kind = parseJsonLossless(trimmed)?.kind;
  return kind === "object" || kind === "array";
};
