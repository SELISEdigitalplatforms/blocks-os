import { useCallback } from "react";
import { useNotificationListener } from "@/modules/logic/hooks/use-notification-listener";
import { useWorkflow } from "@/modules/logic/workflow/hooks";
import { useWorkflowStoreApi } from "@/modules/logic/workflow/store";
import type { WorkflowState } from "@/modules/logic/workflow/store/workflow-store";
import { workflowService } from "@/modules/logic/workflow/services/workflow.service";
import { EXECUTION_STATUS_COMPLETED, EXECUTION_STATUS_FAILED } from "@/modules/logic/workflow/constants";
import { showErrorToast } from "@/hooks/use-toast";
import { tStatic } from "@seliseblocks/genesis-os";

const WORKFLOW_MODULE = "logic.workflow";

type NotificationInformation = { code?: unknown; workflowId?: string; executionId?: string; data?: string };

/** The notification's payload, from a SignalR frame (string or object) in any of its known shapes. */
const readNotificationPayload = (data: unknown): { Information?: NotificationInformation } | null => {
  const cleanData = typeof data === "string" && data.endsWith("\x1e") ? data.slice(0, -1) : data;
  const denormalizedData = typeof cleanData === "string" ? JSON.parse(cleanData) : cleanData;
  const payloadStr =
    denormalizedData?.arguments?.length > 0
      ? denormalizedData.arguments[0]?.denormalizedPayload
      : denormalizedData?.message?.denormalizedPayload || denormalizedData?.denormalizedPayload;
  if (!payloadStr) return null;
  return typeof payloadStr === "string" ? JSON.parse(payloadStr) : payloadStr;
};

/** A finished run of `workflowId` with its execution id (undefined when the payload has none), or null for anything else. */
const readFinishedRun = (data: unknown, workflowId: string | null | undefined): { executionId?: string } | null => {
  const information = readNotificationPayload(data)?.Information;
  const code = information?.code;
  if (code !== EXECUTION_STATUS_COMPLETED && code !== EXECUTION_STATUS_FAILED) return null;
  // Every tab of the user receives every run's notification: act only on this workflow's runs (#145).
  if (!information?.workflowId || information.workflowId !== workflowId) return null;
  return { executionId: information.executionId || information.data };
};

type WorkflowStoreApi = ReturnType<typeof useWorkflowStoreApi>;

/**
 * Passes a finished run to the tracked manual run. Returns true when it was that run and the run is now
 * finished; false when the notification is still open for a listening tab.
 */
const takeManualRunResult = async (
  storeApi: WorkflowStoreApi,
  executionId: string | undefined,
  finishManualRun: (executionId: string) => Promise<void>,
): Promise<boolean> => {
  const manualRun = storeApi.getState().manualRun;
  if (manualRun?.status === "starting") {
    // The run may finish before its start response arrives; the start handler checks this buffer.
    if (executionId) storeApi.getState().addEarlyFinished(executionId);
    return false;
  }
  if (manualRun?.status === "running" && executionId === manualRun.executionId) {
    await finishManualRun(executionId);
    return true;
  }
  return false;
};

/**
 * Ends the tracked manual run with its execution: clears the run state, makes the run the source run for
 * Execute step and loads it into the canvas. Errors propagate to the caller.
 */
export const useFinishManualRun = () => {
  const storeApi = useWorkflowStoreApi();
  return useCallback(
    async (executionId: string) => {
      const { setManualRun, clearEarlyFinished, setNextExecutionId } = storeApi.getState();
      setManualRun(null);
      clearEarlyFinished();
      setNextExecutionId(executionId);
      const executionData = await workflowService.getWorkflowExecutionById({ executionId });
      if (executionData?.data) {
        storeApi
          .getState()
          .setStepExecutionData(executionData as Parameters<WorkflowState["setStepExecutionData"]>[0]);
      }
    },
    [storeApi],
  );
};

export const useWorkflowNotification = () => {
  const { isListening, setIsListening, listeningNodeId, workflowId, setStepExecutionData,setNextExecutionId } = useWorkflow();
  const storeApi = useWorkflowStoreApi();
  const finishManualRun = useFinishManualRun();

  const stopListening = useCallback(() => {
    if (!isListening || !listeningNodeId || !workflowId) return;
    workflowService.triggerListener({
      WorkflowId: workflowId,
      TriggerId: listeningNodeId,
      EnableListener: false,
    }).catch((err) => {
      showErrorToast({ errors: err.message || tStatic(WORKFLOW_MODULE, "USE_WORKFLOW_NOTIFICATION.FAILED_TO_DISABLE_LISTENER") });
    });
    setIsListening(false);
  }, [isListening, listeningNodeId, workflowId, setIsListening]);

  const loadListeningResult = useCallback(async (executionId: string) => {
    const executionData = await workflowService.getWorkflowExecutionById({ executionId });
    if (executionData?.data) {
      setStepExecutionData(executionData as Parameters<typeof setStepExecutionData>[0]);
    }
  }, [setStepExecutionData]);

  const handleNotification = useCallback(async (data: unknown) => {
    // The run state is read from the store, not this render: the start response and a notification can race.
    if (!isListening && !storeApi.getState().manualRun) return;
    try {
      const finishedRun = readFinishedRun(data, workflowId);
      if (!finishedRun) return;
      const { executionId } = finishedRun;
      if (await takeManualRunResult(storeApi, executionId, finishManualRun)) return;
      // Anything else is another run of this workflow; only a listening tab takes it as its test result.
      if (!isListening) return;

      setNextExecutionId(executionId ?? null);
      stopListening();
      if (executionId) await loadListeningResult(executionId);
    } catch (error) {
      showErrorToast({ errors: (error instanceof Error ? error.message : "") || tStatic(WORKFLOW_MODULE, "USE_WORKFLOW_NOTIFICATION.FAILED_TO_PARSE_WORKFLOWNOTIFICATION") });
    }
  }, [isListening, workflowId, storeApi, finishManualRun, stopListening, loadListeningResult, setNextExecutionId]);


  useNotificationListener("WorkflowNotification", handleNotification);
};
