import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { flushDrafts } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { openMerge } from "@/modules/logic/function-app/components/scm/scm-open";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { useScmStore } from "@/modules/logic/function-app/components/scm/scm-store";
import { useSaveVersion, useSaveVersionAndDeploy } from "@/modules/logic/function-app/components/scm/use-scm";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";

export const CONFLICTS_LEFT_KEY = "SCM.CONFLICTS_LEFT";

/** Saves the draft as a version (and deploys it), with the message and the conflict / failure outcomes. */
export const useSaveActions = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { refetch } = useWorkspace();
  const { message, setMessage } = useScmStore();
  const save = useSaveVersion();
  const saveAndDeploy = useSaveVersionAndDeploy();
  const openDeploy = useDeployDialog((state) => state.open);
  const [notStarted, setNotStarted] = useState<{ commitId: string; reason: string } | null>(null);

  /** Open drafts are saved first, then the version read fresh so the save does not start stale. */
  const freshVersion = async () => {
    await flushDrafts();
    const { data } = await refetch();
    if (!data) throw new Error("workspace");
    return data.version;
  };

  const onConflicts = (conflicts: string[]) => {
    showInfoToast({ description: t(CONFLICTS_LEFT_KEY, { count: conflicts.length }) });
    if (conflicts[0]) openMerge(conflicts[0]);
  };

  const saveOnly = async () => {
    try {
      const result = await save.mutateAsync({ message, version: await freshVersion() });
      if (!result.committed) return onConflicts(result.conflicts);
      setMessage("");
      showSuccessToast({ description: t("SCM.SAVED") });
    } catch (error) {
      showErrorToast({ errors: scmErrorMessage(error, t("SCM.SAVE_FAILED")) });
    }
    return undefined;
  };

  const saveThenDeploy = async () => {
    try {
      const { saved, deploy, deployError } = await saveAndDeploy.mutateAsync({ message, version: await freshVersion() });
      if (!saved.committed || !saved.commit) return onConflicts(saved.conflicts);
      setMessage("");
      if (deploy) openDeploy({ commitId: saved.commit.id, deployId: deploy.deployId });
      else setNotStarted({ commitId: saved.commit.id, reason: scmErrorMessage(deployError, t("SCM.DEPLOY_NOT_STARTED")) });
    } catch (error) {
      showErrorToast({ errors: scmErrorMessage(error, t("SCM.SAVE_FAILED")) });
    }
    return undefined;
  };

  return {
    saveOnly,
    saveThenDeploy,
    isSaving: save.isPending || saveAndDeploy.isPending,
    notStarted,
    dismissNotStarted: () => setNotStarted(null),
  };
};
