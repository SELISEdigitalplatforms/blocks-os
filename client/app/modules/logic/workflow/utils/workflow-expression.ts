/**
 * The workflow `{{…}}` expression grammar, mirrored from the server's resolver
 * (`server/src/DomainServices/Workflow.DomainService/Nodes/NodeExecutorBase.cs`): `parseExpression` /
 * `TryReadExpression` for tokens, `ResolveExpressionValue` for the prefix dispatch, `SelectNodeReference`,
 * `SelectJsonExpression`, `ResolveContextExpressionValue`, `TrySelectBsonPath` and the `$VAR` name collector.
 * The server is the reference: when it changes, change this file to match.
 *
 * The check is shape only: it does not look at data, secrets or node order. Pure; never throws.
 */

export type ExpressionToken = {
  /** Index of the first "{" in the source text. */
  start: number;
  /** Index just past the final "}". */
  end: number;
  /** `text.slice(start, end)`, e.g. "{{ $json.x }}". */
  raw: string;
  /** The inner text trimmed, e.g. "$json.x". */
  expr: string;
};

const MAX_INT32 = 2147483647;
const DIGITS = /^[0-9]+$/;

/** Same as the server's `$node` regex; .NET's `.` excludes only "\n", hence `[^\n]`. */
const NODE_REFERENCE = /^\$node\["([^"]+)"\]\.json\.output(?:\.([^\n]+)|(\[[^\n]+))?$/;

/** The server collects `$VAR` names from the raw text with this shape before the run. */
const VARIABLE_TOKEN = /^\{\{\$VAR\.[A-Za-z0-9._:-]+\}\}$/;

/**
 * Server token shape `\{\{([^{}]+)\}\}`, scanned left to right without overlap. The inner text may span
 * lines. `{{}}`, an unclosed `{{…` and single braces are not tokens.
 */
export function tokenizeExpressions(text: string): ExpressionToken[] {
  const tokens: ExpressionToken[] = [];
  if (!text) return tokens;

  let i = 0;
  while (i < text.length - 1) {
    if (text[i] !== "{" || text[i + 1] !== "{") {
      i++;
      continue;
    }
    let k = i + 2;
    while (k < text.length && text[k] !== "{" && text[k] !== "}") k++;
    if (k > i + 2 && k + 1 < text.length && text[k] === "}" && text[k + 1] === "}") {
      const raw = text.slice(i, k + 2);
      tokens.push({ start: i, end: k + 2, raw, expr: raw.slice(2, -2).trim() });
      i = k + 2;
    } else {
      i++;
    }
  }
  return tokens;
}

/**
 * Mirrors `TrySelectBsonPath`'s parsing: "." is skipped, "[" must hold ASCII digits up to 2147483647 then
 * "]", and anything else starts a name that runs to the next "." or "[". An empty path is valid.
 */
function isValidPath(path: string): boolean {
  let i = 0;
  while (i < path.length) {
    const c = path[i];
    if (c === ".") {
      i++;
    } else if (c === "[") {
      const close = path.indexOf("]", i + 1);
      if (close < 0) return false;
      const index = path.slice(i + 1, close);
      if (!DIGITS.test(index) || Number(index) > MAX_INT32) return false;
      i = close + 1;
    } else {
      while (i < path.length && path[i] !== "." && path[i] !== "[") i++;
    }
  }
  return true;
}

function isValidNodeReference(expr: string, nodeNames: ReadonlySet<string>): boolean {
  const match = NODE_REFERENCE.exec(expr);
  if (!match || !nodeNames.has(match[1])) return false;
  return isValidPath(match[2] ?? match[3] ?? "");
}

function isValidJsonExpression(expr: string): boolean {
  if (expr === "$json" || expr === "$json.output") return true;
  if (expr.startsWith("$json.output.")) return isValidPath(expr.slice("$json.output.".length));
  if (expr.startsWith("$json.output[")) return isValidPath(expr.slice("$json.output".length));
  if (expr.startsWith("$json.")) return isValidPath(expr.slice("$json.".length));
  if (expr.startsWith("$json[")) return isValidPath(expr.slice("$json".length));
  return false;
}

/**
 * True when the server would accept and look up this token: the first matching prefix decides, in the
 * server's order (`$node`, `$json`, `$context`, `$VAR.`); anything else is invalid. `nodeNames` holds the
 * workflow's node `name`s, matched exactly (the server keys ancestors by name, ordinal).
 */
export function isResolvableExpression(token: ExpressionToken, nodeNames: ReadonlySet<string>): boolean {
  const { expr } = token;
  if (expr.startsWith("$node")) return isValidNodeReference(expr, nodeNames);
  if (expr.startsWith("$json")) return isValidJsonExpression(expr);
  if (expr.startsWith("$context")) return expr.startsWith("$context.") && expr.length > "$context.".length;
  if (expr.startsWith("$VAR.")) return VARIABLE_TOKEN.test(token.raw);
  return false;
}
