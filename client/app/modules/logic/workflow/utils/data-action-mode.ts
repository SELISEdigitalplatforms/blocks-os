/**
 * The Data Action node's request mode (Raw Query over GraphQL, REST, or the legacy Guided mode) and the REST path
 * helpers its inspector uses. The path rules are the Data REST playground's own (`checkGatewayPath`), imported
 * read-only so the node and the playground accept the same paths; the server applies a copy of them on every run.
 */

import { gatewayBaseUrl } from "@/modules/data/data-gateway/rest/gateway-base";
import {
  checkGatewayPath,
  hasItemIdPlaceholder,
  type PathRefusal,
} from "@/modules/data/data-gateway/rest/path-guard";
import { splitRequestLine } from "@/modules/data/data-gateway/rest/request-line";
import { GATEWAY_VERBS } from "@/modules/data/data-gateway/rest/route-segments";

export type DataActionMode = "graphql" | "rest" | "guided";

/** The REST methods, in the Data REST playground's order. Literal protocol tokens, never translated. */
export const REST_METHODS = ["GET", "POST", "PATCH", "PUT", "DELETE"] as const;

/** The stored key the REST path field also writes when a pasted path carries query parameters. */
export const REST_QUERY_PARAMS_KEY = "restQueryParams";

/**
 * The node's mode, derived from what is stored (the server derives it the same way): `requestMode` "rest" (any case)
 * is REST; otherwise `rawQueryMode` true is Raw Query, and false, missing or null is Guided.
 */
export function dataActionMode(
  parameters: Record<string, unknown> | null | undefined,
): DataActionMode {
  const requestMode = parameters?.requestMode;
  if (typeof requestMode === "string" && requestMode.toLowerCase() === "rest") return "rest";
  return parameters?.rawQueryMode === true ? "graphql" : "guided";
}

/** What choosing a mode stores. `rawQueryMode` stays in step so readers of the flag alone see "not Guided". */
export function dataActionModePatch(mode: DataActionMode): {
  requestMode: DataActionMode;
  rawQueryMode: boolean;
} {
  return { requestMode: mode, rawQueryMode: mode !== "guided" };
}

/** The modes offered: Raw Query and REST, plus Guided only while the node is still Guided. */
export function dataActionModeValues(
  parameters: Record<string, unknown> | null | undefined,
): DataActionMode[] {
  return dataActionMode(parameters) === "guided"
    ? ["graphql", "rest", "guided"]
    : ["graphql", "rest"];
}

/** Why a REST path is refused: a playground refusal, or an `{itemId}` placeholder left in it. */
export type NodeRestPathProblem = PathRefusal | "item-id";

const EXPRESSION_TOKEN = /\{\{[^{}]+\}\}/g;

/**
 * The problem with a REST path as typed, or null. Each `{{…}}` stands for one value, which the server encodes as one
 * segment, so it is checked as a plain `x`. An empty path is not reported here: the placeholder shows what to type,
 * and the server refuses it on a run.
 */
export function checkNodeRestPath(
  path: string,
  base: string = gatewayBaseUrl(),
): NodeRestPathProblem | null {
  const masked = path.replace(EXPRESSION_TOKEN, "x");
  if (masked === "") return null;
  const check = checkGatewayPath(masked, base);
  if (!check.ok) return check.refusal;
  return hasItemIdPlaceholder(masked) ? "item-id" : null;
}

const ITEM_ID_PLACEHOLDER = "{itemId}";

/**
 * Path suggestions, as the playground's request bar makes them: `/{name}` per entity, and once the first segment
 * (before any `:`) names an entity, its record route and its custom-method routes.
 */
export function restPathSuggestions(path: string, entityNames: string[]): string[] {
  const entityPaths = entityNames.map((name) => `/${name}`);
  const first = (path.split("/")[1] ?? "").split(":")[0];
  if (!entityNames.includes(first)) return entityPaths;
  return [
    ...entityPaths,
    `/${first}/${ITEM_ID_PLACEHOLDER}`,
    ...GATEWAY_VERBS.map((verb) => `/${first}:${verb}`),
  ];
}

/**
 * A pasted request line split as the playground splits it: the part before the first `?` is the path, and each
 * `name=value` after it is merged into the stored parameters, replacing a row of the same name. Null when the text
 * has no `?`, so the paste goes in as typed.
 */
export function splitPastedRestPath(
  text: string,
  currentParams: unknown,
): { path: string; params: Record<string, string> } | null {
  if (!text.includes("?")) return null;
  const { path, query } = splitRequestLine(text);
  const params: Record<string, string> = {};
  if (currentParams && typeof currentParams === "object" && !Array.isArray(currentParams)) {
    for (const [name, value] of Object.entries(currentParams as Record<string, unknown>)) {
      params[name] = typeof value === "string" ? value : String(value ?? "");
    }
  }
  for (const [name, value] of query) params[name] = value;
  return { path, params };
}
