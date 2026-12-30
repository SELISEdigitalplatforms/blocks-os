import { useEffect, useMemo, useRef, useState } from "react";
import { loader, type Monaco } from "@monaco-editor/react";
import { tStatic } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import {
  installSdkTypes,
  registerAddPackageAction,
  setActionTypes,
  showPackageMarkers,
  watchMarkers,
} from "@/modules/logic/function-app/components/problems/monaco-bridge";
import {
  countProblems,
  problemsFromBlocked,
  problemsFromBuild,
  problemsFromMarkers,
  problemsFromMissing,
  problemsFromSecurity,
  sortProblems,
} from "@/modules/logic/function-app/components/problems/problem-model";
import { useProblemsStore } from "@/modules/logic/function-app/components/problems/problems-store";
import { useSecurityScanStore } from "@/modules/logic/function-app/components/problems/security-scan-store";
import { versionNumbers } from "@/modules/logic/function-app/components/scm/scm-logic";
import { useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import { FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDeployRecord, useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { usePackageList } from "@/modules/logic/function-app/hooks/use-package-list";
import { checkBeforeAdd } from "@/modules/logic/function-app/hooks/use-package-scan";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { actionTypesOf } from "@/modules/logic/function-app/utils/action-types";
import { blockedImports, missingPackageImports } from "@/modules/logic/function-app/utils/code-scan";
import type { IBuildFinding } from "@/modules/logic/function-app/types/function-app.types";
import { pickLatestVersion } from "@/modules/logic/function-app/utils/package-version";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

const notInstalled = (name: string) => tStatic(FUNCTION_APP_MODULE, "RUNS_PANEL.PROBLEMS_NOT_INSTALLED", { name });
const blockedMessage = (name: string) => tStatic(FUNCTION_APP_MODULE, "RUNS_PANEL.PROBLEMS_BLOCKED_MODULE", { name });
const addAction = (name: string) => tStatic(FUNCTION_APP_MODULE, "RUNS_PANEL.PROBLEMS_ADD_PACKAGE", { name });

/** `GET deploys` items carry the first build errors as `findings`; used until the full report is loaded. */
const listFindings = (deploy: unknown): IBuildFinding[] => (deploy as { findings?: IBuildFinding[] } | undefined)?.findings ?? [];

/** Group title of the security check: "version vN" when the number is known, else the short id. */
const useSecurityGroup = (commitId: string | null) => {
  const versions = useVersions(VERSIONS_PAGE, null, { enabled: !!commitId });
  if (!commitId) return "";
  const number = versionNumbers(versions.data?.items ?? [], versions.data?.totalCount ?? 0).get(commitId);
  return tStatic(FUNCTION_APP_MODULE, "SECURITY.GROUP", { version: number ? `v${number}` : shortId(commitId) });
};

/** Everything the PROBLEMS panel and the status bar count: editor checks, missing packages, the last build, the security check. */
export const useProblems = () => {
  const markers = useProblemsStore((state) => state.markers);
  const { snapshot, packages, isLoading } = usePackageList();
  const deploys = useDeploys(1);
  const latestDeploy = deploys.data?.items[0];
  const record = useDeployRecord(latestDeploy?.deployId);
  const security = useSecurityScanStore((state) => state.findings);
  const securityGroup = useSecurityGroup(useSecurityScanStore((state) => state.commitId));

  const missing = useMemo(() => missingPackageImports(snapshot, packages), [snapshot, packages]);
  const blocked = useMemo(() => blockedImports(snapshot), [snapshot]);
  const problems = useMemo(() => {
    const report = record.data?.report;
    const paths = [...snapshot.keys()];
    const build = [
      ...problemsFromBuild(report?.errors ?? listFindings(latestDeploy), "error", paths),
      ...problemsFromBuild(report?.warnings ?? [], "warning", paths),
    ];
    const checks = problemsFromSecurity(security, securityGroup);
    return sortProblems([...problemsFromMarkers(markers), ...problemsFromMissing(missing, notInstalled), ...problemsFromBlocked(blocked, blockedMessage), ...build, ...checks]);
  }, [markers, missing, blocked, record.data, snapshot, latestDeploy, security, securityGroup]);

  return { problems, counts: countProblems(problems), missing, isLoading };
};

/**
 * Keeps the editor in step with the workspace: loads Monaco, installs the typed SDK, watches the markers, warns under
 * imports of packages that are not installed and gives the quick fix its "add the latest version" action. Mount it once
 * (the status bar item does).
 */
export const useProblemsRuntime = () => {
  const [monaco, setMonaco] = useState<Monaco | null>(null);
  const list = usePackageList();
  const { missing } = useProblems();
  const latest = useRef(list);
  useEffect(() => {
    latest.current = list;
  });

  useEffect(() => {
    let active = true;
    loader
      .init()
      .then((instance) => {
        if (active) setMonaco(instance);
      })
      .catch(() => undefined);
    return () => {
      active = false;
    };
  }, []);

  useEffect(() => {
    if (!monaco) return undefined;
    installSdkTypes(monaco);
    registerAddPackageAction(monaco, addAction);
    return watchMarkers(monaco);
  }, [monaco]);

  const actionTypes = useMemo(() => actionTypesOf(list.snapshot), [list.snapshot]);
  useEffect(() => {
    if (monaco) setActionTypes(monaco, actionTypes);
  }, [monaco, actionTypes]);

  useEffect(() => {
    if (!monaco) return undefined;
    showPackageMarkers(monaco, missing, notInstalled);
    const subscription = monaco.editor.onDidCreateModel(() => showPackageMarkers(monaco, missing, notInstalled));
    return () => subscription.dispose();
  }, [monaco, missing]);

  useEffect(() => {
    const addLatest = async (name: string): Promise<boolean> => {
      try {
        const version = pickLatestVersion(await functionAppService.getPackageVersions(name));
        if (!version) {
          showErrorToast({ errors: tStatic(FUNCTION_APP_MODULE, "RUNS_PANEL.PROBLEMS_NO_VERSION", { name }) });
          return false;
        }
        if (!(await checkBeforeAdd(name, version))) return false;
        const added = await latest.current.add(name, version);
        if (added) showInfoToast({ description: tStatic(FUNCTION_APP_MODULE, "RUNS_PANEL.PROBLEMS_ADDED", { name, version }) });
        return added;
      } catch (error) {
        showErrorToast({ errors: errorInfo(error).message ?? tStatic(FUNCTION_APP_MODULE, "RUNS_PANEL.PROBLEMS_ADD_FAILED", { name }) });
        return false;
      }
    };
    useProblemsStore.getState().setAddPackage(addLatest);
    return () => useProblemsStore.getState().setAddPackage(null);
  }, []);
};
