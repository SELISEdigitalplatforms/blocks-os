import { ChevronDown, ChevronRight } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { FileIcon } from "@/modules/logic/function-app/components/workbench/parts/file-icon";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { formatRelativeTime } from "@/modules/logic/lib/format";
import { markOf } from "@/modules/logic/function-app/utils/workspace";
import { authorName, decodeDiffTarget, versionBadge, versionNumbers } from "@/modules/logic/function-app/components/scm/scm-logic";
import { openDiff } from "@/modules/logic/function-app/components/scm/scm-open";
import { useScmStore } from "@/modules/logic/function-app/components/scm/scm-store";
import { useVersions, VERSIONS_PAGE } from "@/modules/logic/function-app/components/scm/use-scm";
import { VersionBadgeView } from "@/modules/logic/function-app/components/scm/versions-section";
import { DRAFT } from "@/modules/logic/function-app/components/scm/scm.types";
import "@/modules/logic/function-app/components/scm/scm.css";

/** The file of the focused editor tab (a code tab, or the file of a diff tab). */
const useFocusedFile = () =>
  useEditorStore((state) => {
    const tab = activeTab(state.layout);
    if (tab?.kind === "file") return tab.target;
    if (tab?.kind === "diff") return decodeDiffTarget(tab.target)?.path ?? null;
    return null;
  });

/** The file history: the versions that changed one file (plus its draft); a click shows that change. */
export const FileTimeline = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const chosen = useScmStore((state) => state.timelinePath);
  const focused = useFocusedFile();
  const path = chosen ?? focused;
  const { data, isLoading, isError, refetch } = useVersions(VERSIONS_PAGE, path, { enabled: !!path });
  const { data: all } = useVersions(VERSIONS_PAGE);
  const { data: copy } = useWorkspace();
  const { data: settings } = useFunctionAppSettings();

  if (!path) return <p className="wb-placeholder">{t("SCM.TIMELINE_EMPTY")}</p>;

  const versions = data?.items ?? [];
  const numbers = versionNumbers(all?.items ?? [], all?.totalCount ?? 0);
  const file = copy?.files.find((item) => item.path === path);
  const draftMark = file ? markOf(file, copy?.conflicts ?? []) : null;

  const body = () => {
    if (isLoading) return <p className="wb-placeholder">{t("SCM.LOADING")}</p>;
    if (isError) {
      return (
        <p className="wb-placeholder">
          <span>{t("SCM.LOAD_FAILED")} </span>
          <button type="button" className="scm-link" onClick={() => refetch()}>
            {t("SCM.RETRY")}
          </button>
        </p>
      );
    }
    return (
      <ul>
        {draftMark && copy && (
          <li className="scm-timeline-item">
            <button type="button" className="scm-timeline-row" onClick={() => openDiff({ path, from: copy.baseCommitId, to: DRAFT })}>
              <span className="scm-dot" data-draft="true" aria-hidden="true" />
              <strong>{t("SCM.DRAFT")}</strong>
              <span className="truncate">{t("SCM.NOT_SAVED_YET")}</span>
              <span />
              <span className="scm-dim">{t("SCM.YOU_NOW")}</span>
            </button>
            <button type="button" className="scm-link" onClick={() => openDiff({ path, from: copy.baseCommitId, to: DRAFT })}>
              {t("SCM.COMPARE")}
            </button>
          </li>
        )}
        {versions.map((version) => {
          const badge = versionBadge(version.id, settings);
          const number = numbers.get(version.id);
          return (
            <li key={version.id} className="scm-timeline-item">
              <button type="button" className="scm-timeline-row" onClick={() => openDiff({ path, from: version.parentId, to: version.id })}>
                <span className="scm-dot" data-live={badge === "live"} aria-hidden="true" />
                <strong>{number ? `v${number}` : ""}</strong>
                <span className="truncate">{version.message || t("SCM.NO_DESCRIPTION")}</span>
                <VersionBadgeView badge={badge} />
                <span className="scm-dim">
                  {authorName(version.authorEmail, version.authorId)} · {formatRelativeTime(version.createdAt)}
                </span>
              </button>
              <button type="button" className="scm-link" onClick={() => openDiff({ path, from: version.id, to: DRAFT })}>
                {t("SCM.COMPARE")}
              </button>
            </li>
          );
        })}
      </ul>
    );
  };

  return (
    <div className="scm-timeline">
      <div className="scm-timeline-head">
        <FileIcon path={path} />
        <strong>{path}</strong>
        <span>{t("SCM.TIMELINE_COUNT", { count: data?.totalCount ?? versions.length })}</span>
      </div>
      {body()}
    </div>
  );
};

/**
 * "File history" at the bottom of Changes: the history of the file in focus (or the one picked with "Show file
 * history"). Closed by default; it reads the versions only while open.
 */
export const FileHistorySection = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const open = useScmStore((state) => state.historyOpen);
  const setOpen = useScmStore((state) => state.setHistoryOpen);
  return (
    <section aria-label={t("SCM.FILE_HISTORY")}>
      <div className="wb-section-head">
        <button type="button" className="scm-section-toggle" aria-expanded={open} onClick={() => setOpen(!open)}>
          {open ? <ChevronDown className="h-4 w-4" /> : <ChevronRight className="h-4 w-4" />}
          <span>{t("SCM.FILE_HISTORY")}</span>
        </button>
      </div>
      {open && <FileTimeline />}
    </section>
  );
};
