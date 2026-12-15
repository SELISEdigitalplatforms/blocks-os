import { api } from "@/lib/http-client";
import { FUNCTION_APP_ENDPOINTS as E } from "@/modules/logic/function-app/constants/function-app.constant";
import { query } from "@/modules/logic/function-app/utils/query";
import {
  type IWorkspaceChangeOp,
  type IWorkspaceChangesResult,
} from "@/modules/logic/function-app/types/functions-editor.types";
import type {
  IAuditEvent,
  IConfigStatus,
  IFunctionAppSettings,
  INpmPackageHit,
  INpmPackageVersions,
  IPage,
  IRecordLivePayload,
  IUpdateSettingsPayload,
  IWorkingCopy,
  IWorkspaceCommit,
  IWorkspaceFileContent,
  IWorkspaceSaveResult,
} from "@/modules/logic/function-app/types/function-app.types";

/** Calls of the OS API (`api.logic`): workspace, settings, config status, live record, OS audit, packages. */
export class FunctionAppService {
  private readonly http = api.logic;

  // Workspace
  getWorkspace = (): Promise<IWorkingCopy> => this.http.get(E.WORKSPACE);

  getFile = (path: string, commitId?: string | null): Promise<IWorkspaceFileContent> =>
    this.http.get(`${E.WORKSPACE_FILE}${query({ path, commitId })}`);

  saveFile = (path: string, content: string, expectedVersion: number): Promise<IWorkspaceSaveResult> =>
    this.http.put(E.WORKSPACE_FILE, { path, content, expectedVersion });

  deleteFile = (path: string, expectedVersion: number): Promise<{ version: number }> =>
    this.http.delete(`${E.WORKSPACE_FILE}${query({ path, expectedVersion })}`);

  getHistory = (page: number, size: number, path?: string | null): Promise<IPage<IWorkspaceCommit>> =>
    this.http.get(`${E.WORKSPACE_HISTORY}${query({ page, size, path })}`);

  getCommit = (commitId: string): Promise<IWorkspaceCommit> =>
    this.http.get(`${E.WORKSPACE_COMMITS}/${encodeURIComponent(commitId)}`);

  // Settings
  getSettings = (): Promise<IFunctionAppSettings> => this.http.get(E.SETTINGS);

  updateSettings = (payload: IUpdateSettingsPayload): Promise<IFunctionAppSettings> =>
    this.http.put(E.SETTINGS, payload);

  /** OS records what a deploy or rollback that succeeded made live (OS BE never asks the service). */
  recordLive = (payload: IRecordLivePayload): Promise<IFunctionAppSettings> => this.http.post(E.LIVE, payload);

  // Monitor
  /** OS's own audit (settings, config, plan, lockfile, live commit); `functionBeService.getAudit` adds the service's. */
  getOsAudit = (page: number, size: number): Promise<IPage<IAuditEvent>> => this.http.get(`${E.MONITOR_AUDIT}${query({ page, size })}`);

  // Packages
  searchPackages = (q: string, size = 20): Promise<INpmPackageHit[]> =>
    this.http.get(`${E.PACKAGES_SEARCH}${query({ q, size })}`);

  getPackageVersions = (name: string): Promise<INpmPackageVersions> =>
    this.http.get(`${E.PACKAGES_VERSIONS}${query({ name })}`);

  // Functions editor: batch of workspace changes
  /** All changes in one step (one version, one answer); a stale `expectedVersion` answers 409. */
  applyChanges = (ops: IWorkspaceChangeOp[], expectedVersion: number): Promise<IWorkspaceChangesResult> =>
    this.http.post(E.WORKSPACE_CHANGES, { expectedVersion, ops });

  // Settings editor: set / not set of config names and secrets (never values), one config value
  getConfigStatus = (names: readonly string[], secrets: readonly string[]): Promise<IConfigStatus> =>
    this.http.get(`${E.CONFIG_STATUS}${query({ names: names.join(","), secrets: secrets.join(",") })}`);

  setConfigValue = (key: string, value: string): Promise<IFunctionAppSettings> =>
    this.http.put(`${E.SETTINGS_CONFIG}/${encodeURIComponent(key)}`, { value });

  /** Removes one config value (the OS keeps no value of that name; functions reading it then see it as not set). */
  removeConfigValue = (key: string): Promise<IFunctionAppSettings> =>
    this.http.delete(`${E.SETTINGS_CONFIG}/${encodeURIComponent(key)}`);
}

export const functionAppService = new FunctionAppService();
