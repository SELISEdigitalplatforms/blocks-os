import { api } from "@/lib/http-client";
import { FUNCTION_APP_ENDPOINTS as E } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IPage, IWorkspaceDiffEntry } from "@/modules/logic/function-app/types/function-app.types";
import type {
  IConfigStatus,
  IConflictView,
  IDeployListItem,
  IDiffQuery,
  IDiffSummaryEntry,
  ISaveVersionResult,
  IWorkspaceUpdateResult,
} from "@/modules/logic/function-app/components/scm/scm.types";

const query = (params: Record<string, string | number | null | undefined>) => {
  const search = new URLSearchParams();
  Object.entries(params).forEach(([key, value]) => {
    if (value !== null && value !== undefined && value !== "") search.set(key, String(value));
  });
  const text = search.toString();
  return text ? `?${text}` : "";
};

const CONFIG_STATUS = E.SETTINGS.replace(/\/settings$/, "/config-status");

/** Source control calls of the workspace: compare, save a version, discard, restore, get latest, conflicts. */
export class ScmService {
  private readonly http = api.logic;

  getDiff = (diff: IDiffQuery): Promise<IWorkspaceDiffEntry[]> =>
    this.http.get(`${E.WORKSPACE_DIFF}${query({ from: diff.from, to: diff.to, path: diff.path })}`);

  getDiffSummary = (diff: IDiffQuery): Promise<IDiffSummaryEntry[]> =>
    this.http.get(`${E.WORKSPACE_DIFF}/summary${query({ from: diff.from, to: diff.to, path: diff.path })}`);

  /** 409: a stale version (`{ code, message }`) or the conflicts a merge left (`committed` false). */
  saveVersion = (message: string, expectedVersion: number): Promise<ISaveVersionResult> =>
    this.http.post(E.WORKSPACE_COMMIT, { message: message.trim() || undefined, expectedVersion });

  /** One file (path) or every change back to the last saved version. */
  discard = (expectedVersion: number, path?: string | null): Promise<{ version: number }> =>
    this.http.post(E.WORKSPACE_DISCARD, { expectedVersion, path: path ?? undefined });

  /** A new version with exactly the files of an older one. */
  restoreVersion = (commitId: string, message?: string): Promise<ISaveVersionResult> =>
    this.http.post(`${E.WORKSPACE}/versions/${encodeURIComponent(commitId)}/restore`, { message });

  /** Takes the newest saved version into the draft without saving. */
  getLatest = (expectedVersion: number): Promise<IWorkspaceUpdateResult> =>
    this.http.post(`${E.WORKSPACE}/update`, { expectedVersion });

  getConflict = (path: string): Promise<IConflictView> => this.http.get(`${E.WORKSPACE}/conflicts${query({ path })}`);

  getDeploys = (page: number, size: number): Promise<IPage<IDeployListItem>> =>
    this.http.get(`${E.DEPLOYS}${query({ page, size })}`);

  getConfigStatus = (names: readonly string[], secrets: readonly string[]): Promise<IConfigStatus> =>
    this.http.get(`${CONFIG_STATUS}${query({ names: names.join(","), secrets: secrets.join(",") })}`);
}

export const scmService = new ScmService();
