import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { functionBeService } from "@/modules/logic/function-app/services/function-be.service";
import { scmService } from "@/modules/logic/function-app/components/scm/scm.service";
import { withStaleRetry } from "@/modules/logic/function-app/components/scm/scm-logic";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import type { IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";
import type { ISaveVersionResult, IWorkspaceUpdateResult } from "@/modules/logic/function-app/components/scm/scm.types";

/**
 * Saves the draft as a new version. A merge that left conflicts comes back as `committed: false` (the server answers
 * 409 with the result), not as an error.
 */
export const saveVersion = async (message: string, version: number): Promise<ISaveVersionResult> => {
  try {
    return await withStaleRetry(version, (current) => scmService.saveVersion(message, current));
  } catch (error) {
    const info = errorInfo(error);
    if (info.conflicts) return { committed: false, commit: null, conflicts: info.conflicts, version };
    throw error;
  }
};

export interface ISaveAndDeployResult {
  saved: ISaveVersionResult;
  deploy: IDeployEntry | null;
  /** The version was saved but the deploy did not start: the version stays, the person can deploy again. */
  deployError: unknown;
}

/** Saves a version, then deploys it. A failed deploy start never undoes the save. */
export const saveVersionAndDeploy = async (message: string, version: number): Promise<ISaveAndDeployResult> => {
  const saved = await saveVersion(message, version);
  if (!saved.committed || !saved.commit) return { saved, deploy: null, deployError: null };
  try {
    return { saved, deploy: await functionBeService.deploy(saved.commit.id), deployError: null };
  } catch (error) {
    return { saved, deploy: null, deployError: error };
  }
};

/**
 * One file (path), several files one after the other (a rename: its new and its old path), or every change (null) back
 * to the last saved version. Each discard answers the draft's new version; the next one uses it.
 */
export const discardChanges = async (version: number, path: string | readonly string[] | null): Promise<{ version: number }> => {
  if (path === null || typeof path === "string") return withStaleRetry(version, (current) => scmService.discard(current, path));
  let current = version;
  for (const one of path) current = (await withStaleRetry(current, (expected) => scmService.discard(expected, one))).version;
  return { version: current };
};

/** Takes the newest saved version into the draft; `conflicts` lists the files that need a choice. */
export const getLatest = (version: number): Promise<IWorkspaceUpdateResult> =>
  withStaleRetry(version, (current) => scmService.getLatest(current));

/** Saves a file of the draft (merge result, reverted block). */
export const saveDraftFile = (path: string, content: string, version: number) =>
  withStaleRetry(version, (current) => functionAppService.saveFile(path, content, current));
