import { useState } from "react";
import { ChevronDown, ChevronRight, GitCompare, History, ListChecks, Rocket, Undo2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { ConfirmDialog } from "@/components/confirm-dialog/confirm-dialog";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { FileIcon } from "@/modules/logic/function-app/components/workbench/parts/file-icon";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { isRunningDeploy, useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { formatRelativeTime } from "@/modules/logic/lib/format";
import { authorName, splitPath, versionBadge, versionNumbers, type VersionBadge } from "@/modules/logic/function-app/components/scm/scm-logic";
import { openDiff } from "@/modules/logic/function-app/components/scm/scm-open";
import { scmErrorMessage } from "@/modules/logic/function-app/components/scm/scm-errors";
import { useScmStore } from "@/modules/logic/function-app/components/scm/scm-store";
import { useDiffSummary, useRestoreVersion, useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import { DRAFT } from "@/modules/logic/function-app/components/scm/scm.types";
import type { IWorkspaceCommit } from "@/modules/logic/function-app/types/function-app.types";
import { markOf } from "@/modules/logic/function-app/utils/workspace";

const ICON = "h-4 w-4";
const SMALL_ICON = "h-3.5 w-3.5";
/** Deploys read to find the one of a version (the list the deploy toast and the header share). */
const DEPLOYS_LOOKUP = 10;

/** "Live" / "Previous live" next to a version. */
export const VersionBadgeView = ({ badge }: Readonly<{ badge: VersionBadge }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (!badge) return null;
  return (
    <span className="scm-badge" data-kind={badge}>
      {badge === "live" ? t("SCM.LIVE") : t("SCM.PREVIOUS_LIVE")}
    </span>
  );
};

type FilesMode = "changes" | "draft";

/** The files of an open version: what it changed, or how it differs from the draft. Click opens the diff. */
const VersionFiles = ({ version, mode }: Readonly<{ version: IWorkspaceCommit; mode: FilesMode }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const pair = mode === "changes" ? { from: version.parentId, to: version.id } : { from: version.id, to: DRAFT };
  const { data: files, isLoading, isError } = useDiffSummary(pair);
  if (isLoading) return <p className="scm-empty">{t("SCM.LOADING")}</p>;
  if (isError) return <p className="scm-error">{t("SCM.LOAD_FAILED")}</p>;
  if (!files?.length) return <p className="scm-empty">{mode === "draft" ? t("SCM.SAME_AS_DRAFT") : t("SCM.NO_FILES")}</p>;
  return (
    <div className="scm-version-files">
      {files.map((file) => {
        const mark = markOf(file, []);
        const { name, folder } = splitPath(file.path);
        return (
          <div key={file.path} className="wb-row" data-deleted={file.status === "deleted"}>
            <button type="button" className="wb-row-main" style={{ paddingLeft: 10 }} title={file.path} onClick={() => openDiff({ path: file.path, ...pair })}>
              <FileIcon path={file.path} />
              <span className="wb-label" style={{ flex: "none", maxWidth: "60%" }}>
                {name}
              </span>
              <span className="scm-dim">{folder}</span>
              <span className="flex-1" />
              {mark && <span className={`wb-mark wb-mark-${mark}`}>{mark}</span>}
            </button>
          </div>
        );
      })}
    </div>
  );
};

interface IVersionBodyProps {
  version: IWorkspaceCommit;
  number: number;
  onRestore: () => void;
}

const VersionBody = ({ version, number, onRestore }: Readonly<IVersionBodyProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [mode, setMode] = useState<FilesMode>("changes");
  const openDeploy = useDeployDialog((state) => state.open);
  const { data: deploys } = useDeploys(DEPLOYS_LOOKUP);
  const deployOfVersion = deploys?.items.find((item) => item.commitId === version.id);
  return (
    <div className="scm-version-body">
      <VersionFiles version={version} mode={mode} />
      <div className="scm-actions">
        <button type="button" className="scm-btn scm-btn-secondary" aria-pressed={mode === "changes"} onClick={() => setMode("changes")}>
          <History className={SMALL_ICON} />
          <span>{t("SCM.VIEW_CHANGES")}</span>
        </button>
        <button type="button" className="scm-btn scm-btn-secondary" aria-pressed={mode === "draft"} onClick={() => setMode("draft")}>
          <GitCompare className={SMALL_ICON} />
          <span>{t("SCM.COMPARE_WITH_DRAFT")}</span>
        </button>
        <button type="button" className="scm-btn scm-btn-secondary" onClick={onRestore}>
          <Undo2 className={SMALL_ICON} />
          <span>{t("SCM.RESTORE")}</span>
        </button>
        {deployOfVersion && (
          <button
            type="button"
            className="scm-btn scm-btn-secondary"
            onClick={() => openDeploy({ deployId: deployOfVersion.deployId, commitId: version.id, readOnly: !isRunningDeploy(deployOfVersion) })}
          >
            <ListChecks className={SMALL_ICON} />
            <span>{t("DEPLOY.VIEW_STEPS")}</span>
          </button>
        )}
        <button type="button" className="scm-btn" onClick={() => openDeploy({ commitId: version.id })}>
          <Rocket className={SMALL_ICON} />
          <span>{t("SCM.DEPLOY_THIS", { number })}</span>
        </button>
      </div>
      <p className="scm-hint">{t("SCM.RESTORE_HINT")}</p>
    </div>
  );
};

/** The first row: the draft's changes, not saved yet. */
const DraftRow = ({ count }: Readonly<{ count: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <li className="scm-version" style={{ cursor: "default" }}>
      <span className="scm-dot" data-draft="true" aria-hidden="true" />
      <div className="scm-version-line">
        <span className="scm-version-title" data-draft="true">
          {t("SCM.DRAFT_TITLE", { count })}
        </span>
      </div>
      <div className="scm-version-meta">{t("SCM.DRAFT_META")}</div>
    </li>
  );
};

/** "Versions": every saved version, newest first, with Live / Previous live, files and actions of the open one. */
export const VersionsSection = ({ draftChanges }: Readonly<{ draftChanges: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [expanded, setExpanded] = useState(true);
  const [size, setSize] = useState(VERSIONS_PAGE);
  const [restoring, setRestoring] = useState<IWorkspaceCommit | null>(null);
  const { data, isLoading, isError, refetch } = useVersions(size);
  const { data: settings } = useFunctionAppSettings();
  const { selectedVersion, selectVersion } = useScmStore();
  const restore = useRestoreVersion();
  const versions = data?.items ?? [];
  const total = data?.totalCount ?? 0;
  const numbers = versionNumbers(versions, total);
  const liveNumber = settings?.deployedCommitId ? numbers.get(settings.deployedCommitId) : undefined;

  const confirmRestore = async () => {
    if (!restoring) return;
    try {
      await restore.mutateAsync({ commitId: restoring.id });
      showSuccessToast({ description: t("SCM.RESTORED") });
      setRestoring(null);
    } catch (error) {
      showErrorToast({ errors: scmErrorMessage(error, t("SCM.RESTORE_FAILED")) });
    }
  };

  const body = () => {
    if (isLoading) return <p className="scm-empty">{t("SCM.LOADING")}</p>;
    if (isError) {
      return (
        <p className="scm-error">
          <span>{t("SCM.LOAD_FAILED")} </span>
          <button type="button" className="scm-link" onClick={() => refetch()}>
            {t("SCM.RETRY")}
          </button>
        </p>
      );
    }
    if (versions.length === 0 && draftChanges === 0) return <p className="scm-empty">{t("SCM.NO_VERSIONS")}</p>;
    return (
      <ol className="scm-versions">
        {draftChanges > 0 && <DraftRow count={draftChanges} />}
        {versions.map((version) => {
          const number = numbers.get(version.id) ?? 1;
          const badge = versionBadge(version.id, settings);
          const isOpen = selectedVersion === version.id;
          return (
            <li key={version.id} className="scm-version" data-selected={isOpen}>
              <span className="scm-dot" data-live={badge === "live"} aria-hidden="true" />
              <button
                type="button"
                className="scm-section-toggle"
                style={{ display: "block", width: "100%", textAlign: "left", textTransform: "none", letterSpacing: 0 }}
                aria-expanded={isOpen}
                onClick={() => selectVersion(isOpen ? null : version.id)}
              >
                <span className="scm-version-line">
                  <span className="scm-version-title">{version.message || t("SCM.NO_DESCRIPTION")}</span>
                  <VersionBadgeView badge={badge} />
                </span>
                <span className="scm-version-meta" style={{ display: "block" }}>
                  {t("SCM.VERSION_META", { number, author: authorName(version.authorEmail, version.authorId), time: formatRelativeTime(version.createdAt) })}
                </span>
              </button>
              {isOpen && <VersionBody version={version} number={number} onRestore={() => setRestoring(version)} />}
            </li>
          );
        })}
      </ol>
    );
  };

  return (
    <section aria-label={t("SCM.VERSIONS")}>
      <div className="wb-section-head">
        <button type="button" className="scm-section-toggle" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
          {expanded ? <ChevronDown className={ICON} /> : <ChevronRight className={ICON} />}
          <span>{t("SCM.VERSIONS")}</span>
        </button>
        {liveNumber && <span className="scm-sub">{t("SCM.LIVE_IS", { number: liveNumber })}</span>}
      </div>
      {expanded && body()}
      {expanded && versions.length < total && (
        <button type="button" className="scm-more" onClick={() => setSize(size + VERSIONS_PAGE)}>
          {t("SCM.SHOW_MORE")}
        </button>
      )}
      <ConfirmDialog
        open={restoring !== null}
        onOpenChange={(next) => !next && setRestoring(null)}
        title={t("SCM.RESTORE_TITLE", { number: restoring ? (numbers.get(restoring.id) ?? "") : "" })}
        description={t("SCM.RESTORE_TEXT")}
        confirmLabel={t("SCM.RESTORE")}
        cancelLabel={t("common:CANCEL")}
        onConfirm={() => {
          confirmRestore().catch(() => undefined);
        }}
        isPending={restore.isPending}
      />
    </section>
  );
};
