import type { WorkflowNode } from "@/modules/logic/workflow/models/node.model";

type TriggerLike = Pick<WorkflowNode, "category" | "type">;

/** A Manual Trigger: started only from the editor's Execute Workflow (Workflow/ManualRun), never by publishing. */
export const isManualTrigger = (node: TriggerLike): boolean =>
  node.category === "trigger" && node.type === "manual";

/** Which publish warning the editor shows: none, some triggers are manual, or every trigger is manual. */
export type ManualPublishWarning = "none" | "some" | "all";

export const manualPublishWarning = (nodes: readonly TriggerLike[]): ManualPublishWarning => {
  const triggers = nodes.filter((node) => node.category === "trigger");
  const manualCount = triggers.filter(isManualTrigger).length;
  if (manualCount === 0) return "none";
  return manualCount === triggers.length ? "all" : "some";
};

/** The most finished-run ids kept while a manual run's start request is in flight. */
export const EARLY_FINISHED_LIMIT = 20;

/** How long the editor shows a manual run as running without its finished notification. */
export const MANUAL_RUN_TIMEOUT_MS = 120_000;

/** The server's refusal text from a Workflow/ManualRun answer (`errors.Message`), or "" when it has none. */
export const manualRunErrorMessage = (
  errors: Record<string, string> | string | null | undefined,
): string => {
  if (!errors) return "";
  if (typeof errors === "string") return errors;
  return errors.Message ?? errors.message ?? "";
};
