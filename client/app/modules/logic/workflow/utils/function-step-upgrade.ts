import type { WorkflowNode } from "@/modules/logic/workflow/models/node.model";

/** v3 settings a function step saved as v1/v2 does not have; their values keep the old behaviour (POST by id). */
const V3_DEFAULTS: Readonly<Record<string, unknown>> = {
  route: "",
  method: "POST",
  pathParameters: {},
  queryParameters: {},
  headers: {},
  inputMode: "item",
  inputExpression: "",
  timeoutSeconds: 60,
};

/**
 * Fills the v3 settings a function step lacks (in memory only). The old keys (`functionId`, `inputMode`,
 * `inputExpression`) mean the same in v3, so nothing is renamed; the ignored `waitTimeoutSec` is dropped.
 * Any other node, or a step that has every setting, comes back unchanged (the same object).
 */
export const fillFunctionStepDefaults = <T extends WorkflowNode>(node: T): T => {
  if (node.category !== "action" || node.type !== "function") return node;
  const parameters = node.parameters ?? {};
  const missing = Object.keys(V3_DEFAULTS).filter((key) => parameters[key] === undefined || parameters[key] === null);
  if (missing.length === 0 && !("waitTimeoutSec" in parameters)) return node;

  const next: Record<string, unknown> = { ...parameters };
  delete next.waitTimeoutSec;
  for (const key of missing) next[key] = V3_DEFAULTS[key];
  return { ...node, parameters: next };
};
