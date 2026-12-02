import { useEffect, useMemo, useRef, useState } from "react";
import { loader, type Monaco } from "@monaco-editor/react";
import { tStatic } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import {
  installSdkTypes,
  registerAddPackageAction,
  showPackageMarkers,
  watchMarkers,
} from "@/modules/logic/function-app/components/problems/monaco-bridge";
import {
  countProblems,
  problemsFromBuild,
  problemsFromMarkers,
  problemsFromMissing,
  sortProblems,
} from "@/modules/logic/function-app/components/problems/problem-model";
import { useProblemsStore } from "@/modules/logic/function-app/components/problems/problems-store";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDeployRecord, useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { usePackageList } from "@/modules/logic/function-app/hooks/use-package-list";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { missingPackageImports } from "@/modules/logic/function-app/utils/code-scan";
import type { IBuildFinding } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

const notInstalled = (name: string) => tStatic(FUNCTION_APP_MODULE, "RUNS_PANEL.PROBLEMS_NOT_INSTALLED", { name });
const addAction = (name: string) => tStatic(FUNCTION_APP_MODULE, "RUNS_PANEL.PROBLEMS_ADD_PACKAGE", { name });

/** `GET deploys` items carry the first build errors as `findings`; used until the full report is loaded. */
const listFindings = (deploy: unknown): IBuildFinding[] => (deploy as { findings?: IBuildFinding[] } | undefined)?.findings ?? [];

/** Everything the PROBLEMS panel and the status bar count: editor checks, missing packages, the last build. */
export const useProblems = () => {
  const markers = useProblemsStore((state) => state.markers);
  const { snapshot, packages, isLoading } = usePackageList();
  const deploys = useDeploys(1);
  const latestDeploy = deploys.data?.items[0];
  const record = useDeployRecord(latestDeploy?.deployId);

  const missing = useMemo(() => missingPackageImports(snapshot, packages), [snapshot, packages]);
  const problems = useMemo(() => {
    const report = record.data?.report;
    const paths = [...snapshot.keys()];
    const build = [
      ...problemsFromBuild(report?.errors ?? listFindings(latestDeploy), "error", paths),
      ...problemsFromBuild(report?.warnings ?? [], "warning", paths),
    ];
    return sortProblems([...problemsFromMarkers(markers), ...problemsFromMissing(missing, notInstalled), ...build]);
  }, [markers, missing, record.data, snapshot, latestDeploy]);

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

  useEffect(() => {
    if (!monaco) return undefined;
    showPackageMarkers(monaco, missing, notInstalled);
    const subscription = monaco.editor.onDidCreateModel(() => showPackageMarkers(monaco, missing, notInstalled));
    return () => subscription.dispose();
  }, [monaco, missing]);

  useEffect(() => {
    const addLatest = async (name: string): Promise<boolean> => {
      try {
        const versions = await functionAppService.getPackageVersions(name);
        const version = versions.latest ?? versions.versions.at(-1);
        if (!version) {
          showErrorToast({ errors: tStatic(FUNCTION_APP_MODULE, "RUNS_PANEL.PROBLEMS_NO_VERSION", { name }) });
          return false;
        }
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
