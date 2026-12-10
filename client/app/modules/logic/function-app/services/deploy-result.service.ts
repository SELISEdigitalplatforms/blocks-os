import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { functionBeService } from "@/modules/logic/function-app/services/function-be.service";
import type { IDeployEntry, IDeployRecord, IFunctionAppSettings } from "@/modules/logic/function-app/types/function-app.types";

/** Deploys read to find the build a rollback returned to (the service keeps them newest first). */
const ROLLBACK_LOOKUP_SIZE = 100;

/** What a finished deploy or rollback needs to be recorded: the fields both the record and a list item carry. */
export interface FinishedDeploy {
  deployId: string;
  kind: IDeployRecord["kind"];
  status: string;
  commitId?: string | null;
  buildId?: string | null;
}

/**
 * The commit a rollback made live: the record's own commit when the service gives it, else the commit of the deploy
 * that built the same build. Null when it cannot be told (the deploy is past the service's history).
 */
const rollbackCommitOf = async (record: FinishedDeploy): Promise<string | null> => {
  if (record.commitId) return record.commitId;
  if (!record.buildId) return null;
  const deploys = await functionBeService.getDeploys(0, ROLLBACK_LOOKUP_SIZE);
  return deploys.items.find((item) => item.kind === "deploy" && item.buildId === record.buildId && item.commitId)?.commitId ?? null;
};

/**
 * Records in OS what a deploy or rollback that succeeded made live: the commit and, for a deploy, the build's lockfile
 * (read from the service as text). OS BE never asks the service, so the console carries the result. Null when there is
 * nothing to record (not succeeded, or the live commit cannot be told). Safe to call twice: OS records a deploy once.
 */
export const recordDeployResult = async (deploy: FinishedDeploy): Promise<IFunctionAppSettings | null> => {
  if (deploy.status !== "succeeded") return null;
  if (deploy.kind === "rollback") {
    const commitId = await rollbackCommitOf(deploy);
    if (!commitId) return null;
    return functionAppService.recordLive({ deployId: deploy.deployId, kind: "rollback", commitId, lockfile: null });
  }
  if (!deploy.commitId) return null;
  const lockfile = await functionBeService.getDeployLockfile(deploy.deployId);
  return functionAppService.recordLive({ deployId: deploy.deployId, kind: "deploy", commitId: deploy.commitId, lockfile });
};

/**
 * The newest succeeded deploy OS has not recorded yet (its console was closed before the deploy ended), or null.
 * `items` are newest first; a recorded deploy newer than or equal to it means nothing is missing.
 */
export const deployToCatchUp = (items: readonly IDeployEntry[], liveDeployId: string | null | undefined): IDeployEntry | null => {
  const newestIndex = items.findIndex((item) => item.status === "succeeded");
  if (newestIndex === -1) return null;
  const liveIndex = liveDeployId ? items.findIndex((item) => item.deployId === liveDeployId) : -1;
  if (liveIndex !== -1 && liveIndex <= newestIndex) return null;
  return items[newestIndex];
};
