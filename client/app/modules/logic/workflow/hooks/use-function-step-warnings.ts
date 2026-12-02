import { useMemo } from "react";
import { useQuery } from "@tanstack/react-query";
import { useWorkflowStore } from "@/modules/logic/workflow/store";
import { loadDeployedFunctions } from "@/modules/logic/workflow/services/deployed-functions.service";
import { functionIdOf, functionStepWarnings } from "@/modules/logic/workflow/utils/function-step-warnings";
import { functionStepWarningText } from "@/modules/logic/workflow/utils/function-step-warning-text";
import type { WorkflowNode } from "@/modules/logic/workflow/models/node.model";

export const DEPLOYED_FUNCTIONS_QUERY_KEY = ["logic", "workflow", "deployed-functions"] as const;

const isFunctionStep = (node: Pick<WorkflowNode, "category" | "type"> | undefined) =>
  node?.category === "action" && node.type === "function";

/** The deployed functions, loaded only while the workflow has a function step. A failed load shows no warning. */
const useDeployedFunctions = (enabled: boolean) =>
  useQuery({
    queryKey: DEPLOYED_FUNCTIONS_QUERY_KEY,
    queryFn: loadDeployedFunctions,
    enabled,
    staleTime: 30_000,
    retry: false,
  });

/** The warning text of one function step (empty for any other node, or when there is nothing to say). */
export const useFunctionStepWarning = (nodeId: string): string => {
  const nodesMap = useWorkflowStore((state) => state.nodesMap);
  const node = nodesMap[nodeId];
  const enabled = isFunctionStep(node);
  const { data: functions } = useDeployedFunctions(enabled);
  return useMemo(() => {
    if (!enabled || !node) return "";
    return functionStepWarningText(functionStepWarnings(functionIdOf(node.parameters), functions, Object.values(nodesMap)));
  }, [enabled, node, functions, nodesMap]);
};

/** One line per function step with a warning, as `"<step name>: <warning>"`, for the publish dialog. */
export const useFunctionStepWarningLines = (): string[] => {
  const nodesMap = useWorkflowStore((state) => state.nodesMap);
  const steps = useMemo(() => Object.values(nodesMap).filter(isFunctionStep), [nodesMap]);
  const { data: functions } = useDeployedFunctions(steps.length > 0);
  return useMemo(() => {
    const nodes = Object.values(nodesMap);
    return steps
      .map((step) => ({ name: step.name, text: functionStepWarningText(functionStepWarnings(functionIdOf(step.parameters), functions, nodes)) }))
      .filter((line) => line.text)
      .map((line) => `${line.name}: ${line.text}`);
  }, [steps, functions, nodesMap]);
};
