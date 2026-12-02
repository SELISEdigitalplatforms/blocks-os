import type { BuildStage, IBuildEntry, IBuildReport, IDeployEntry, IDeployRecord, IFunctionAppSettings } from "@/modules/logic/function-app/types/function-app.types";
import { stepOfStage, type DeployStepKey } from "@/modules/logic/function-app/utils/deploy-steps";

/** What a past deploy is now. */
export type DeployLabel = "running" | "live" | "failed" | "replaced" | "cancelled" | "rollback";

export const deployLabel = (entry: IDeployEntry, settings: IFunctionAppSettings | undefined): DeployLabel => {
  if (entry.status === "queued" || entry.status === "running") return "running";
  if (entry.kind === "rollback") return "rollback";
  if (entry.status === "failed") return "failed";
  if (entry.status === "superseded") return "cancelled";
  return entry.commitId && entry.commitId === settings?.deployedCommitId ? "live" : "replaced";
};

/** A replaced deploy can be rolled back to when it is the one before the live one (the service rolls back one step). */
export const canRollBackTo = (entry: IDeployEntry, settings: IFunctionAppSettings | undefined) =>
  deployLabel(entry, settings) === "replaced" && !!entry.commitId && entry.commitId === settings?.previousCommitId;

export const durationOf = (entry: IDeployEntry) =>
  entry.finishedAt ? Math.max(0, Date.parse(entry.finishedAt) - Date.parse(entry.requestedAt)) : null;

export const reportOf = (build: Pick<IBuildEntry, "reportJson"> | null | undefined): IBuildReport | null => {
  if (!build?.reportJson) return null;
  try {
    return JSON.parse(build.reportJson) as IBuildReport;
  } catch {
    return null;
  }
};

/** The step a failed build stopped at, or null. */
export const failedStepOf = (build: IBuildEntry | undefined): DeployStepKey | null => {
  if (!build || build.status === "succeeded") return null;
  const stage = (reportOf(build)?.stage ?? build.stage) as BuildStage | null;
  return stage ? stepOfStage(stage) : null;
};

/**
 * A deploy record for the steps list when the service no longer has it: the OS entry plus the stored build report.
 */
export const recordFromHistory = (entry: IDeployEntry, build: IBuildEntry | null | undefined): IDeployRecord => {
  const report = reportOf(build);
  return {
    deployId: entry.deployId,
    tenantId: entry.tenantId,
    kind: entry.kind,
    commitId: entry.commitId ?? undefined,
    buildId: entry.buildId ?? undefined,
    status: entry.status as IDeployRecord["status"],
    stage: entry.status === "queued" || entry.status === "running" ? "building" : "done",
    createdAt: entry.requestedAt,
    updatedAt: entry.finishedAt ?? entry.requestedAt,
    report: report ?? undefined,
    error: entry.errorCode && !report?.errors.length ? { code: entry.errorCode, message: entry.errorCode, fix: "" } : undefined,
    warnings: [],
  };
};

export interface ISbomComponent {
  name: string;
  version: string;
}

/** The packages of a CycloneDX SBOM (name@version), sorted. */
export const sbomComponents = (json: string | null | undefined): ISbomComponent[] => {
  if (!json) return [];
  try {
    const parsed = JSON.parse(json) as { components?: { name?: unknown; version?: unknown; group?: unknown }[] };
    return (parsed.components ?? [])
      .filter((item) => typeof item.name === "string")
      .map((item) => ({
        name: typeof item.group === "string" && item.group ? `${item.group}/${item.name as string}` : (item.name as string),
        version: typeof item.version === "string" ? item.version : "",
      }))
      .sort((a, b) => a.name.localeCompare(b.name));
  } catch {
    return [];
  }
};
