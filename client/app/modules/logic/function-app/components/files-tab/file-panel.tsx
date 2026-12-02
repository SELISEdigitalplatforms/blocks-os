import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Loader2, Save } from "lucide-react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, WORKSPACE_PATHS, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { DEFAULT_FILES } from "@/modules/logic/function-app/constants/templates";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { ChangeDelta } from "@/modules/logic/function-app/components/change-list/change-list";
import { SaveConflictBanner } from "@/modules/logic/function-app/components/save-conflict/save-conflict";
import { WorkspaceDiff, WorkspaceEditor } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";
import { PHASE_KEYS } from "@/modules/logic/function-app/constants/phases";
import { useFileDraft } from "@/modules/logic/function-app/hooks/use-file-draft";
import { useDiscardFiles, useWorkspaceDiff, useWorkspaceFile } from "@/modules/logic/function-app/hooks/use-workspace";
import type { ICheckFinding, IWorkingCopy, IWorkspaceDiffEntry, IWorkspaceFile } from "@/modules/logic/function-app/types/function-app.types";
import type { MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";
import { parseMiddlewareSettings } from "@/modules/logic/function-app/utils/settings-files";
import { languageOf, markOf, type ChangeMark as ChangeMarkValue, middlewareNameOf, middlewareSettingsFile } from "@/modules/logic/function-app/utils/workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";

export type FileMode = "changes" | "edit";

interface IFilePanelProps {
  workspace: IWorkingCopy;
  path: string;
  mode: FileMode;
  onModeChange: (mode: FileMode) => void;
  onCommit: () => void;
  snapshot: ReadonlyMap<string, string>;
}

const Segmented = ({ mode, onModeChange, canDiff }: { mode: FileMode; onModeChange: (mode: FileMode) => void; canDiff: boolean }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const options: { value: FileMode; key: string; disabled?: boolean }[] = [
    { value: "changes", key: "FILES.CHANGES", disabled: !canDiff },
    { value: "edit", key: "FILES.EDIT" },
  ];
  return (
    <div className="inline-flex h-8 items-center rounded-md bg-muted p-0.5" role="tablist">
      {options.map((option) => (
        <button
          key={option.value}
          type="button"
          role="tab"
          aria-selected={mode === option.value}
          disabled={option.disabled}
          className={cn(
            "inline-flex h-7 items-center rounded-sm px-3 text-xs font-medium text-muted-foreground disabled:opacity-50",
            mode === option.value && "bg-background text-foreground shadow-sm",
          )}
          onClick={() => onModeChange(option.value)}
        >
          {t(option.key)}
        </button>
      ))}
    </div>
  );
};

interface IPanelHeaderProps {
  path: string;
  mark: ChangeMarkValue | null;
  middlewareName: string | null;
  middlewarePhases: MiddlewarePhase[];
  mode: FileMode;
  onModeChange: (mode: FileMode) => void;
  canDiff: boolean;
  entry?: IWorkspaceDiffEntry;
  baseCommitId: string | null;
  onDiscard?: () => void;
  isDiscarding: boolean;
  /** A short label after the file name ("default file · only logs", "read-only"). */
  note?: string | null;
}

const PanelHeader = (props: IPanelHeaderProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { path, mark, middlewareName, middlewarePhases, mode, entry } = props;
  return (
    <div className="flex flex-wrap items-center justify-between gap-3 border-b bg-surface-app pr-4">
      <div className="flex items-center">
        <span className="flex items-center gap-1.5 border-b-2 border-primary px-4 py-2.5 font-mono text-xs font-semibold text-primary">
          {path}
          {mark && <ChangeMark mark={mark} />}
        </span>
        {props.note && <span className="text-xs text-medium-emphasis">{props.note}</span>}
      </div>
      <div className="flex flex-wrap items-center gap-3">
        {middlewareName && (
          <>
            <Badge variant="info" className="rounded-md">
              {t("FILES.MIDDLEWARE_BADGE", { phases: middlewarePhases.map((phase) => t(PHASE_KEYS[phase])).join(", ") })}
            </Badge>
            <Link to={scoped(FUNCTION_APP_ROUTES.MIDDLEWARE(middlewareName))} className="text-xs font-semibold text-primary hover:underline">
              {t("FILES.WHERE_IT_RUNS")}
            </Link>
          </>
        )}
        {mode === "changes" && (
          <span className="hidden items-center gap-1 text-xs text-low-emphasis sm:flex">
            <ChangeDelta entry={entry} />
            <span>{withCode(t("FILES.COMPARED_WITH", { commit: shortId(props.baseCommitId) || "—" }))}</span>
          </span>
        )}
        <Segmented mode={mode} onModeChange={props.onModeChange} canDiff={props.canDiff} />
        {props.onDiscard && (
          <Button size="sm" variant="outline" className="h-8" onClick={props.onDiscard} disabled={props.isDiscarding}>
            {t("FILES.DISCARD")}
          </Button>
        )}
      </div>
    </div>
  );
};

interface IEditorFooterProps {
  language: "typescript" | "json";
  lines: number;
  statusText: string | null;
  isDirty: boolean;
  isSaving: boolean;
  onSave: () => void;
  onCommit: () => void;
}

const EditorFooter = ({ language, lines, statusText, isDirty, isSaving, onSave, onCommit }: IEditorFooterProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex flex-wrap items-center justify-between gap-3 border-t bg-surface-app px-4 py-2.5 text-xs text-medium-emphasis">
      <span>
        {t("FILES.EDITOR_FOOTER", { language: language === "json" ? "JSON" : "TypeScript", lines })}
        {statusText && ` · ${statusText}`}
        {isDirty && ` · ${t("FILES.UNSAVED")}`}
      </span>
      <div className="flex items-center gap-2">
        <Button size="sm" variant="outline" className="h-8 gap-1.5" onClick={onSave} disabled={!isDirty || isSaving}>
          {isSaving ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Save className="h-3.5 w-3.5" />}
          {t("common:SAVE")}
        </Button>
        <Button size="sm" className="h-8" onClick={onCommit}>
          {t("HEADER.COMMIT")}
        </Button>
      </div>
    </div>
  );
};

/** What the on-save check found (shown, never blocking; the build blocks). */
export const FindingsList = ({ findings }: { findings: ICheckFinding[] }) => {
  if (findings.length === 0) return null;
  return (
    <ul className="flex flex-col gap-1 rounded-md border border-warning-200 bg-warning-50 px-4 py-3 text-xs text-warning-800">
      {findings.map((finding) => (
        <li key={`${finding.code}-${finding.where}`}>
          <code className="font-mono font-semibold">{finding.code}</code> {finding.where} — {finding.message} {finding.fix}
        </li>
      ))}
    </ul>
  );
};

/** One file's uncommitted change: the base commit's text against the working copy's. */
const ChangesView = ({
  file,
  baseCommitId,
  entry,
  savedText,
}: {
  file: IWorkspaceFile;
  baseCommitId: string | null;
  entry?: IWorkspaceDiffEntry;
  savedText: string;
}) => {
  const isAdded = file.status === "added";
  const base = useWorkspaceFile(file.path, { commitId: baseCommitId, enabled: !!baseCommitId && !isAdded });
  const original = isAdded ? "" : (base.data?.content ?? entry?.oldContent ?? "");
  const modified = file.status === "deleted" ? "" : (entry?.newContent ?? savedText);
  return <WorkspaceDiff original={original} modified={modified} language={languageOf(file.path)} />;
};

/** The Files tab's right card: one file's uncommitted changes, or the file in the editor. */
export const FilePanel = ({ workspace, path, mode, onModeChange, onCommit, snapshot }: IFilePanelProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const file = workspace.files.find((item) => item.path === path);
  const mark = file ? markOf(file, workspace.conflicts) : null;
  const canDiff = !!mark;
  const shownMode: FileMode = canDiff ? mode : "edit";
  const draft = useFileDraft(file?.status === "deleted" ? null : path);
  const { data: diff } = useWorkspaceDiff(null, null);
  const entry = diff?.find((item) => item.path === path);
  const discardFiles = useDiscardFiles();
  const middlewareName = middlewareNameOf(path);
  const middlewarePhases = middlewareName ? parseMiddlewareSettings(snapshot.get(middlewareSettingsFile(middlewareName))).phases : [];
  const language = languageOf(path);

  if (!file) return <Card className="flex items-center justify-center p-10 text-sm text-medium-emphasis">{t("FILES.PICK_A_FILE")}</Card>;

  const save = async () => {
    try {
      if (await draft.saveDraft()) showSuccessToast({ description: t("FILES.SAVED") });
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
    }
  };

  const discard = async () => {
    try {
      await discardFiles.mutateAsync({ copy: workspace, paths: [path] });
      draft.discardDraft();
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("DISCARD.FAILED") });
    }
  };

  const lines = draft.draft.split("\n").length;
  const isPackageJson = path === WORKSPACE_PATHS.PACKAGE_JSON;
  let note: string | null = null;
  if (isPackageJson) note = t("FILES.PACKAGE_JSON_NOTE");
  else if (DEFAULT_FILES[path] !== undefined && draft.savedText === DEFAULT_FILES[path]) note = t("FILES.DEFAULT_NOTE");
  const statusKey = file.status === "added" ? "FILES.NEW_NOT_COMMITTED" : "FILES.CHANGED_NOT_COMMITTED";

  return (
    <div className="flex min-w-0 flex-col gap-3">
      {draft.conflict && (
        <SaveConflictBanner
          path={path}
          conflict={draft.conflict}
          mine={draft.draft}
          onReloadTheirs={draft.reloadTheirs}
          onKeepMine={() => draft.keepMine()}
        />
      )}
      <Card className="flex min-h-[520px] min-w-0 flex-col overflow-hidden">
        <PanelHeader
          path={path}
          mark={mark}
          middlewareName={shownMode === "edit" ? middlewareName : null}
          middlewarePhases={middlewarePhases}
          mode={shownMode}
          onModeChange={onModeChange}
          canDiff={canDiff}
          entry={entry}
          baseCommitId={workspace.baseCommitId}
          onDiscard={canDiff ? discard : undefined}
          isDiscarding={discardFiles.isPending}
          note={note}
        />

        <div className="min-h-0 flex-1">
          {shownMode === "changes" ? (
            <ChangesView file={file} baseCommitId={workspace.baseCommitId} entry={entry} savedText={draft.savedText} />
          ) : (
            <WorkspaceEditor
              path={path}
              language={language}
              value={draft.draft}
              onChange={draft.setDraft}
              readOnly={file.status === "deleted" || isPackageJson}
              ariaLabel={path}
            />
          )}
        </div>

        {shownMode === "edit" ? (
          <EditorFooter
            language={language}
            lines={lines}
            statusText={mark ? t(statusKey) : null}
            isDirty={draft.isDirty}
            isSaving={draft.isSaving}
            onSave={save}
            onCommit={onCommit}
          />
        ) : (
          <p className="border-t bg-surface-app px-4 py-2.5 text-xs text-medium-emphasis">{t("FILES.CHANGES_NOTE")}</p>
        )}
      </Card>
      <FindingsList findings={draft.findings} />
      {middlewareName && shownMode === "edit" && <p className="text-xs text-medium-emphasis">{t("FILES.MIDDLEWARE_NOTE")}</p>}
    </div>
  );
};
