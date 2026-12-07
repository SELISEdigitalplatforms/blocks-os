import { api } from "@/lib/http-client";
import { SCHEDULER_ENDPOINTS } from "@/modules/logic/scheduler/constants/endpoint.constant";
import type {
  ImportApplyRequest,
  ImportPreview,
  ImportPreviewRequest,
  UnwrappedEnvelope,
} from "@/components/import-review";
import {
  IBaseMutationResponse,
  IBaseResponse,
  ICreateSchedulePayload,
  IDeleteSchedulePayload,
  IGetScheduleExecutionPayload,
  IGetScheduleExecutionResponse,
  IGetScheduleExecutionsPayload,
  IGetScheduleExecutionsResponse,
  IGetSchedulesPayload,
  IGetSchedulesResponse,
  IPreviewScheduleRunsPayload,
  IPreviewScheduleRunsResponse,
  IUpdateSchedulePayload,
  ScheduleExportSelection,
  ScheduleTransferItem,
  ScheduleTransferStarted,
} from "@/modules/logic/scheduler/types/schedule.service.type";

export class ScheduleService {
  private readonly logicHttpClient = api.logic;

  getSchedules = (payload: IGetSchedulesPayload): Promise<IGetSchedulesResponse> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.GET_ALL, payload);
  };

  createSchedule = (payload: ICreateSchedulePayload): Promise<IBaseMutationResponse> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.CREATE, payload);
  };

  updateSchedule = (payload: IUpdateSchedulePayload): Promise<IBaseMutationResponse> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.UPDATE, payload);
  };

  deleteSchedule = (payload: IDeleteSchedulePayload): Promise<IBaseResponse> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.DELETE, payload);
  };

  getScheduleExecutions = (
    payload: IGetScheduleExecutionsPayload,
  ): Promise<IGetScheduleExecutionsResponse> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.GET_EXECUTIONS, payload);
  };

  getScheduleExecution = (
    payload: IGetScheduleExecutionPayload,
  ): Promise<IGetScheduleExecutionResponse> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.GET_EXECUTION, payload);
  };

  previewScheduleRuns = (
    payload: IPreviewScheduleRunsPayload,
  ): Promise<IPreviewScheduleRunsResponse> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.PREVIEW_RUNS, payload);
  };

  /** Starts a background export of the given schedules, or of every visible one (story #258 S4). */
  startExport = (selection: ScheduleExportSelection): Promise<ScheduleTransferStarted> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.START_EXPORT, selection);
  };

  /** Reads an export file once; a refused file throws with `{ code, values }`. */
  readImportFile = (file: File): Promise<UnwrappedEnvelope<ScheduleTransferItem>> => {
    const form = new FormData();
    form.append("file", file, file.name);
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.READ_IMPORT_FILE, form);
  };

  /** The read-only preview: one row per item. */
  previewImport = (request: ImportPreviewRequest<ScheduleTransferItem>): Promise<ImportPreview> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.PREVIEW_IMPORT, request);
  };

  /** Queues the import job with the user's row choices. */
  applyImport = (
    request: ImportApplyRequest<ScheduleTransferItem>,
  ): Promise<ScheduleTransferStarted> => {
    return this.logicHttpClient.post(SCHEDULER_ENDPOINTS.APPLY_IMPORT, request);
  };
}

export const scheduleService = new ScheduleService();
