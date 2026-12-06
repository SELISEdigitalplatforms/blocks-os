import type { WorkflowNode } from "@/modules/logic/workflow/models/node.model";
import type { IDeployedFunction } from "@/modules/logic/workflow/services/deployed-functions.service";

type TriggerLike = Pick<WorkflowNode, "category" | "type" | "parameters">;

/** Webhook sign-in modes that require a signed-in caller (the run then has that user's token). */
const SIGNED_IN_WEBHOOK_AUTH = new Set(["blocksAuthentication", "blocksAuthorization"]);

/**
 * Whether a trigger always has a signed-in user: the Manual Trigger (started in the editor) and a webhook that
 * requires Blocks sign-in. Every other trigger (schedule, Action, email, data change, error, anonymous webhook,
 * any type this bundle does not know) can start a run without one.
 */
export const triggerHasSignedInUser = (node: TriggerLike): boolean => {
  if (node.type === "manual") return true;
  if (node.type === "webhook") return SIGNED_IN_WEBHOOK_AUTH.has(String(node.parameters?.authType ?? ""));
  return false;
};

const triggersOf = (nodes: readonly TriggerLike[]) => nodes.filter((node) => node.category === "trigger");

/** True when at least one trigger can start the workflow without a signed-in user. */
export const canRunWithoutSignedInUser = (nodes: readonly TriggerLike[]): boolean =>
  triggersOf(nodes).some((node) => !triggerHasSignedInUser(node));

/** True when at least one trigger starts the workflow as a signed-in user. */
export const canRunAsSignedInUser = (nodes: readonly TriggerLike[]): boolean =>
  triggersOf(nodes).some(triggerHasSignedInUser);

/** Why a function step will (or may) be refused. Text comes from i18n; this is only the decision. */
export type FunctionStepWarning =
  | { kind: "notDeployed"; functionId: string }
  | { kind: "noHttpTrigger"; functionId: string }
  | { kind: "needsSignedInCaller" }
  | { kind: "accessRules"; roles: string[]; permissions: string[] };

/**
 * The warnings of one function step. Nothing is said while the list could not be loaded (`functions` undefined)
 * or no function is picked yet.
 * - Not in the deployed list: the call answers 404.
 * - No HTTP trigger: the Gateway does not route to it.
 * - Private and the workflow can run without a signed-in user: that run is refused (401).
 * - Access rules and the workflow can run as a signed-in user: a user without them is refused (403).
 */
export const functionStepWarnings = (
  functionId: string,
  functions: readonly IDeployedFunction[] | undefined,
  nodes: readonly TriggerLike[],
): FunctionStepWarning[] => {
  if (!functionId || !functions) return [];
  const fn = functions.find((candidate) => candidate.id === functionId);
  if (!fn) return [{ kind: "notDeployed", functionId }];
  if (!fn.canBeCalledOverHttp) return [{ kind: "noHttpTrigger", functionId }];

  const warnings: FunctionStepWarning[] = [];
  if (fn.needsSignedInCaller && canRunWithoutSignedInUser(nodes)) warnings.push({ kind: "needsSignedInCaller" });
  if (fn.hasAccessRules && canRunAsSignedInUser(nodes)) {
    const resource = fn.access?.resource;
    const permissions = resource ? [resource] : (fn.access?.permissions ?? []);
    warnings.push({ kind: "accessRules", roles: fn.access?.roles ?? [], permissions });
  }
  return warnings;
};

/** The saved function id of a step; anything that is not a string counts as none. */
export const functionIdOf = (parameters: Record<string, unknown> | undefined): string =>
  typeof parameters?.functionId === "string" ? parameters.functionId : "";

/** `"GET /orders/:id"` → `{ method: "GET", path: "/orders/:id" }`; empty or broken text → null (call by id). */
export const parseRoute = (route: unknown): { method: string; path: string } | null => {
  if (typeof route !== "string") return null;
  const trimmed = route.trim();
  const space = trimmed.indexOf(" ");
  if (space <= 0) return null;
  const path = trimmed.slice(space + 1).trim();
  return path.startsWith("/") ? { method: trimmed.slice(0, space), path } : null;
};

/** The names of a route's `:name` parts, plus `*` for a wildcard, in order. */
export const routeParameterNames = (route: unknown): string[] => {
  const parsed = parseRoute(route);
  if (!parsed) return [];
  return parsed.path
    .split("/")
    .filter((segment) => segment.startsWith(":") || segment === "*")
    .map((segment) => (segment === "*" ? "*" : segment.slice(1)));
};

/** A route as the step saves it. */
export const routeValue = (method: string, path: string): string => `${method} ${path}`;
