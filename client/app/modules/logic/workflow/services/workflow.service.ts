import { api } from "@/lib/http-client";
import { WORKFLOW_ENDPOINTS } from "@/modules/logic/workflow/constants/endpoint.constant";
import type {
  ImportApplyRequest,
  ImportPreview,
  ImportPreviewRequest,
  UnwrappedEnvelope,
} from "@/components/import-review";
import {
  IGetWorkflowsPayload,
  IGetWorkflowsResponse,
  IGetWorkflowByIdPayload,
  IGetWorkflowByIdResponse,
  ICreateWorkflowPayload,
  ICreateWorkflowResponse,
  IUpdateWorkflowPayload,
  IUpdateWorkflowResponse,
  IDeleteWorkflowPayload,
  IDeleteWorkflowResponse,
  IDuplicateWorkflowPayload,
  IDuplicateWorkflowResponse,
  IGetWorkflowExecutionsPayload,
  IGetWorkflowExecutionsResponse,
  IGetWorkflowExecutionByIdPayload,
  IGetWorkflowExecutionByIdResponse,
  IGetWorkflowExecutionLogsPayload,
  IGetWorkflowExecutionLogsResponse,
  ICreateWorkflowVersionPayload,
  ICreateWorkflowVersionResponse,
  IGetWorkflowVersionsPayload,
  IGetWorkflowVersionsResponse,
  IPublishWorkflowPayload,
  IPublishWorkflowResponse,
  IPublishNewWorkflowPayload,
  IUnpublishWorkflowPayload,
  IUnpublishWorkflowResponse,
  IRestoreWorkflowPayload,
  IRestoreWorkflowResponse,
  IGetWorkflowByVersionPayload,
  IUpdateWorkflowVersionPayload,
  IUpdateWorkflowVersionResponse,
  IGetLastSuccessfulExecutionPayload,
  // IGetLastSuccessfulExecutionResponse,
  IStepExecuteResponse,
  ITriggerListenerPayload,
  ITriggerListenerResponse,
  IManualRunPayload,
  IManualRunResponse,
  IStepExecutePayload,
  IResumeWorkflowExecutionResponse,
  IUpdateWorkflowSettingsPayload,
  WorkflowExportSelection,
  WorkflowExportStarted,
  WorkflowImportStarted,
  WorkflowTransferItem,
} from "@/modules/logic/workflow/types/workflow.service.type";

export class WorkflowService {
  private readonly LogicHttpClient = api.logic;

  getWorkflows = (payload: IGetWorkflowsPayload): Promise<IGetWorkflowsResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.GET_ALL}`, payload);
  };

  getWorkflowById = async (payload: IGetWorkflowByIdPayload): Promise<IGetWorkflowByIdResponse> => {
    const response = await this.LogicHttpClient.get<IGetWorkflowByIdResponse>(
      `${WORKFLOW_ENDPOINTS.GET}?WorkflowId=${payload.id}`,
    );

    return response;
  };

  createWorkflow = (payload: ICreateWorkflowPayload): Promise<ICreateWorkflowResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.CREATE}`, payload);
  };

  duplicateWorkflow = (payload: IDuplicateWorkflowPayload): Promise<IDuplicateWorkflowResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.DUPLICATE}`, payload);
  };

  updateWorkflow = (payload: IUpdateWorkflowPayload): Promise<IUpdateWorkflowResponse> => {
    return this.LogicHttpClient.put(`${WORKFLOW_ENDPOINTS.UPDATE}`, payload);
  };

  updateWorkflowSettings = (
    payload: IUpdateWorkflowSettingsPayload,
  ): Promise<IUpdateWorkflowResponse> => {
    return this.LogicHttpClient.put(`${WORKFLOW_ENDPOINTS.UPDATE_SETTINGS}`, payload);
  };

  deleteWorkflow = (payload: IDeleteWorkflowPayload): Promise<IDeleteWorkflowResponse> => {
    return this.LogicHttpClient.delete(`${WORKFLOW_ENDPOINTS.DELETE}?id=${payload.id}`);
  };

  getWorkflowExecutions = (
    payload: IGetWorkflowExecutionsPayload,
  ): Promise<IGetWorkflowExecutionsResponse> => {
    const params = new URLSearchParams({
      WorkflowId: payload.workflowId,
    });
    if (payload.pageSize != null) {
      params.set("PageSize", String(payload.pageSize));
    }
    if (payload.beforeId) {
      params.set("BeforeId", payload.beforeId);
    }
    if (payload.afterId) {
      params.set("AfterId", payload.afterId);
    }
    for (const id of payload.refreshIds ?? []) {
      if (id) params.append("RefreshIds", id);
    }
    return this.LogicHttpClient.get(`${WORKFLOW_ENDPOINTS.GET_EXECUTIONS}?${params.toString()}`);
  };

  getWorkflowExecutionById = (
    payload: IGetWorkflowExecutionByIdPayload,
  ): Promise<IGetWorkflowExecutionByIdResponse> => {
    const params = new URLSearchParams({
      ExecutionId: payload.executionId,
    });
    return this.LogicHttpClient.get(`${WORKFLOW_ENDPOINTS.GET_EXECUTION}?${params.toString()}`);
  };

  resumeWorkflowExecution = (
    payload: IGetWorkflowExecutionByIdPayload,
  ): Promise<IResumeWorkflowExecutionResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.RESUME_EXECUTION}`, {
      ExecutionId: payload.executionId,
    });
  };

  getWorkflowExecutionLogs = (
    payload: IGetWorkflowExecutionLogsPayload,
  ): Promise<IGetWorkflowExecutionLogsResponse> => {
    const params = new URLSearchParams({ ExecutionId: payload.executionId });
    return this.LogicHttpClient.get(
      `${WORKFLOW_ENDPOINTS.GET_EXECUTION_LOGS}?${params.toString()}`,
    );
  };

  createWorkflowVersion = (
    payload: ICreateWorkflowVersionPayload,
  ): Promise<ICreateWorkflowVersionResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.CREATE_VERSION}`, payload);
  };

  getWorkflowVersions = (
    payload: IGetWorkflowVersionsPayload,
  ): Promise<IGetWorkflowVersionsResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.GET_VERSIONS}`, payload);
  };

  publishWorkflow = (payload: IPublishWorkflowPayload): Promise<IPublishWorkflowResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.PUBLISH}`, payload);
  };

  publishWorkflowNewVersion = (
    payload: IPublishNewWorkflowPayload,
  ): Promise<IPublishWorkflowResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.PUBLISH_NEW}`, payload);
  };

  unpublishWorkflow = (payload: IUnpublishWorkflowPayload): Promise<IUnpublishWorkflowResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.UNPUBLISH}`, payload);
  };

  restoreWorkflow = (payload: IRestoreWorkflowPayload): Promise<IRestoreWorkflowResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.RESTORE}`, payload);
  };

  getWorkflowByVersion = (
    payload: IGetWorkflowByVersionPayload,
  ): Promise<IGetWorkflowByIdResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.GET_WORKFLOW_BY_VERSION}`, payload);
  };

  updateWorkflowVersion = (
    payload: IUpdateWorkflowVersionPayload,
  ): Promise<IUpdateWorkflowVersionResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.UPDATE_VERSION}`, payload);
  };

  getLastSuccessfulExecution = (
    payload: IGetLastSuccessfulExecutionPayload,
  ): Promise<IGetWorkflowExecutionByIdResponse> => {
    const params = new URLSearchParams({
      workflowId: payload.workflowId,
    });
    return this.LogicHttpClient.get(
      `${WORKFLOW_ENDPOINTS.LAST_SUCCESSFUL_EXECUTION}?${params.toString()}`,
    );
  };

  stepExecute = (payload: IStepExecutePayload): Promise<IStepExecuteResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.STEP_EXECUTE}`, payload);
  };

  triggerListener = (payload: ITriggerListenerPayload): Promise<ITriggerListenerResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.TRIGGER_LISTENER}`, payload);
  };

  manualRun = (payload: IManualRunPayload): Promise<IManualRunResponse> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.MANUAL_RUN}`, payload);
  };

  /** Starts a background export of the given workflows, or of every visible one (story #258 S3). */
  startExport = (selection: WorkflowExportSelection): Promise<WorkflowExportStarted> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.EXPORT}`, selection);
  };

  /** Reads an export file (v1 or a legacy v0 file); a refused file throws with `{ code, values }`. */
  readImportFile = (file: File): Promise<UnwrappedEnvelope<WorkflowTransferItem>> => {
    const form = new FormData();
    form.append("file", file, file.name);
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.IMPORT_READ}`, form);
  };

  /** The read-only preview: one row per item. */
  previewImport = (request: ImportPreviewRequest<WorkflowTransferItem>): Promise<ImportPreview> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.IMPORT_PREVIEW}`, request);
  };

  /** Queues the import job with the user's row choices. */
  applyImport = (
    request: ImportApplyRequest<WorkflowTransferItem>,
  ): Promise<WorkflowImportStarted> => {
    return this.LogicHttpClient.post(`${WORKFLOW_ENDPOINTS.IMPORT_APPLY}`, request);
  };
}

export const workflowService = new WorkflowService();
