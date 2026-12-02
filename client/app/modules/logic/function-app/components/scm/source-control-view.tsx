import { useEffect, useRef, useState, type KeyboardEvent } from "react";
import { Check, ChevronDown, Loader2, MoreHorizontal, RefreshCw, Rocket, Undo2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { flushDrafts } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { useWorkspace, useCommit } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";
import { ChangesSection } from "@/modules/logic/function-app/components/scm/changes-section";
import { VersionsSection } from "@/modules/logic/function-app/components/scm/versions-section";
import { ScmMenu } from "@/modules/logic/function-app/components/scm/scm-menu";
import { authorName } from "@/modules/logic/function-app/components/scm/scm-logic";
import { openMerge } from "@/modules/logic/function-app/components/scm/scm-open";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { useScmStore } from "@/modules/logic/function-app/components/scm/scm-store";
import { refreshScm, useGetLatest, useSaveVersion, useSaveVersionAndDeploy } from "@/modules/logic/function-app/components/scm/use-scm";
import { useQueryClient } from "@tanstack/react-query";
import "@/modules/logic/function-app/components/scm/scm.css";

const ICON = "h-4 w-4";
const CONFLICTS_LEFT_KEY = "SCM.CONFLICTS_LEFT";
const SAVE_VERSION_KEY = "SCM.SAVE_VERSION";

/** "Nadia saved a newer version": the draft is behind the newest saved version. */
const NewerVersionBanner = ({ headCommitId, version }: Readonly<{ headCommitId: string | null; version: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: head } = useCommit(headCommitId);
  const getLatest = useGetLatest();
  const name = authorName(head?.authorEmail, t("SCM.SOMEONE"));

  const run = async () => {
    try {
      const result = await getLatest.mutateAsync({ version });
      if (result.conflicts.length > 0) {
        showInfoToast({ description: t(CONFLICTS_LEFT_KEY, { count: result.conflicts.length }) });
        openMerge(result.conflicts[0]);
      } else {
        showSuccessToast({ description: t("SCM.UP_TO_DATE") });
      }
    } catch (error) {
      showErrorToast({ errors: scmErrorMessage(error, t("SCM.GET_LATEST_FAILED")) });
    }
  };

  return (
    <output className="scm-banner" aria-live="polite">
      <span>
        <strong>{t("SCM.NEWER_VERSION", { name })}</strong> <span>{t("SCM.NEWER_VERSION_HINT")}</span>
      </span>
      <span>
        <button type="button" className="scm-btn" disabled={getLatest.isPending} onClick={() => run()}>
          {getLatest.isPending && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
          <span>{t("SCM.GET_LATEST")}</span>
        </button>
      </span>
    </output>
  );
};

/** Files a merge left with conflicts: each needs a choice before the next save. */
const ConflictsBanner = ({ paths }: Readonly<{ paths: string[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="scm-banner" data-tone="error" role="alert">
      <span>{t(CONFLICTS_LEFT_KEY, { count: paths.length })}</span>
      <span>
        <button type="button" className="scm-btn" onClick={() => openMerge(paths[0])}>
          {t("SCM.RESOLVE")}
        </button>
      </span>
    </div>
  );
};

/** The version was saved but its deploy did not start: the version stays, deploy again from here. */
const DeployNotStarted = ({ commitId, reason, onDismiss }: Readonly<{ commitId: string; reason: string; onDismiss: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const open = useDeployDialog((state) => state.open);
  return (
    <div className="scm-banner" data-tone="error" role="alert">
      <span>
        <strong>{t("SCM.SAVED_NOT_DEPLOYED")}</strong> <span>{reason}</span>
      </span>
      <span className="scm-actions">
        <button
          type="button"
          className="scm-btn"
          onClick={() => {
            onDismiss();
            open({ commitId, start: true });
          }}
        >
          <Rocket className="h-3.5 w-3.5" />
          <span>{t("SCM.DEPLOY_AGAIN")}</span>
        </button>
        <button type="button" className="scm-btn scm-btn-secondary" onClick={onDismiss}>
          {t("SCM.DISMISS")}
        </button>
      </span>
    </div>
  );
};

/** Saves the draft as a version (and deploys it), with the message and the conflict / failure outcomes. */
const useSaveActions = () => {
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

/** The Source Control view: message, Save version (and deploy), changes, newer-version banner and versions. */
export const SourceControlView = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const queryClient = useQueryClient();
  const { data: copy, isError, refetch } = useWorkspace();
  const { message, setMessage, focusMessage } = useScmStore();
  const { saveOnly, saveThenDeploy, isSaving, notStarted, dismissNotStarted } = useSaveActions();
  const [saveMenu, setSaveMenu] = useState(false);
  const [moreMenu, setMoreMenu] = useState(false);
  const [discardAll, setDiscardAll] = useState(false);
  const box = useRef<HTMLTextAreaElement>(null);
  const changes = changeCount(copy);
  const hasConflicts = (copy?.conflicts.length ?? 0) > 0;
  const canSave = changes > 0 && !hasConflicts && !isSaving;

  useEffect(() => {
    if (focusMessage > 0) box.current?.focus();
  }, [focusMessage]);

  const onKey = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    if (event.key === "Enter" && (event.ctrlKey || event.metaKey) && canSave) {
      event.preventDefault();
      saveOnly().catch(() => undefined);
    }
  };

  if (isError) {
    return (
      <div className="scm-error">
        <span>{t("SCM.LOAD_FAILED")} </span>
        <button type="button" className="scm-link" onClick={() => refetch()}>
          {t("SCM.RETRY")}
        </button>
      </div>
    );
  }
  if (!copy) return <p className="scm-empty">{t("SCM.LOADING")}</p>;

  return (
    <div className="scm-root">
      <div className="scm-toolbar">
        <button type="button" className="wb-icon-btn" title={t(SAVE_VERSION_KEY)} aria-label={t(SAVE_VERSION_KEY)} disabled={!canSave} onClick={() => saveOnly()}>
          <Check className={ICON} />
        </button>
        <button type="button" className="wb-icon-btn" title={t("SCM.REFRESH")} aria-label={t("SCM.REFRESH")} onClick={() => refreshScm(queryClient)}>
          <RefreshCw className={ICON} />
        </button>
        <span className="scm-split">
          <button type="button" className="wb-icon-btn" title={t("SCM.MORE")} aria-label={t("SCM.MORE")} aria-haspopup="menu" onClick={() => setMoreMenu(!moreMenu)}>
            <MoreHorizontal className={ICON} />
          </button>
          <ScmMenu
            open={moreMenu}
            onClose={() => setMoreMenu(false)}
            label={t("SCM.MORE")}
            items={changes > 0 ? [{ id: "discard-all", label: t("SCM.DISCARD_ALL"), icon: <Undo2 className={ICON} />, onSelect: () => setDiscardAll(true) }] : []}
          />
        </span>
      </div>
      <div className="scm-view">
        {copy.behind && <NewerVersionBanner headCommitId={copy.headCommitId} version={copy.version} />}
        {hasConflicts && <ConflictsBanner paths={copy.conflicts} />}
        {notStarted && <DeployNotStarted commitId={notStarted.commitId} reason={notStarted.reason} onDismiss={dismissNotStarted} />}
        <div className="scm-box">
          <textarea
            ref={box}
            className="scm-message"
            placeholder={t("SCM.MESSAGE_PLACEHOLDER")}
            aria-label={t("SCM.MESSAGE_PLACEHOLDER")}
            maxLength={500}
            value={message}
            onChange={(event) => setMessage(event.target.value)}
            onKeyDown={onKey}
          />
          <div className="scm-split">
            <button type="button" className="scm-btn scm-btn-main" disabled={!canSave} onClick={() => saveOnly()}>
              {isSaving ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Check className="h-3.5 w-3.5" />}
              <span>{t(SAVE_VERSION_KEY)}</span>
            </button>
            <button
              type="button"
              className="scm-btn scm-btn-drop"
              aria-label={t("SCM.MORE_SAVE")}
              aria-haspopup="menu"
              disabled={!canSave}
              onClick={() => setSaveMenu(!saveMenu)}
            >
              <ChevronDown className="h-3.5 w-3.5" />
            </button>
            <ScmMenu
              open={saveMenu}
              onClose={() => setSaveMenu(false)}
              label={t("SCM.MORE_SAVE")}
              items={[{ id: "save-deploy", label: t("SCM.SAVE_AND_DEPLOY"), icon: <Rocket className={ICON} />, onSelect: () => saveThenDeploy() }]}
            />
          </div>
          <p className="scm-hint">{t("SCM.SAVE_HINT")}</p>
        </div>
        <ChangesSection copy={copy} pendingAll={discardAll} onPendingAllChange={setDiscardAll} />
        <VersionsSection draftChanges={changes} />
      </div>
    </div>
  );
};
