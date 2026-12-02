import { useState } from "react";
import { useLocation, useParams } from "react-router";
import { useT } from "@seliseblocks/genesis-os";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui-kits/select/select";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeList } from "@/modules/logic/function-app/components/change-list/change-list";
import { RestoreDialog, RollbackDialog } from "@/modules/logic/function-app/components/restore-dialogs/restore-dialogs";
import { WorkspaceDiff } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useCommit, useWorkspaceDiff } from "@/modules/logic/function-app/hooks/use-workspace";
import type { IWorkspaceFile } from "@/modules/logic/function-app/types/function-app.types";
import { languageOf } from "@/modules/logic/function-app/utils/workspace";
import { formatRelativeTime } from "@/modules/logic/functions/utils/format";

const PARENT = "parent";

/** One commit: what it changed against its parent (or the live commit), restore a file or all, roll back. */
export const CommitPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { commitId = "" } = useParams();
  const { pathname } = useLocation();
  const { data: commit, isLoading, isError } = useCommit(commitId);
  const { data: settings } = useFunctionAppSettings();
  const [compare, setCompare] = useState(PARENT);
  const [active, setActive] = useState<string | null>(null);
  const [sideBySide, setSideBySide] = useState(false);
  const [restoring, setRestoring] = useState<{ path: string | null } | null>(null);
  const [isRollbackOpen, setIsRollbackOpen] = useState(false);
  const from = compare === PARENT ? (commit?.parentId ?? "") : compare;
  const diff = useWorkspaceDiff(from, commit ? commitId : null, { enabled: !!commit });
  const entries = diff.data ?? [];
  const shown = entries.find((entry) => entry.path === active) ?? entries[0];
  const live = settings?.deployedCommitId ?? null;
  const canRollback = commitId === live && !!settings?.previousCommitId;
  const files: IWorkspaceFile[] = entries.map((entry) => ({ path: entry.path, hash: entry.path, size: 0, status: entry.status }));

  if (isLoading) return <Skeleton className="m-6 h-64" />;
  if (isError || !commit) {
    return (
      <Card className="m-6">
        <CardContent className="py-14 text-center text-sm font-semibold">{t("COMMIT_PAGE.NOT_FOUND")}</CardContent>
      </Card>
    );
  }

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={{ ...FUNCTION_APP_CRUMBS, [pathname]: shortId(commitId) }} />
      </div>
      <section className="flex flex-col gap-6 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t("COMMIT_PAGE.TITLE", { id: shortId(commitId) })}</h1>
            <p className="mt-1 text-sm text-medium-emphasis">{t("COMMIT_PAGE.SUBTITLE")}</p>
          </div>
          <div className="flex flex-wrap gap-2">
            <Button size="sm" variant="outline" onClick={() => setRestoring({ path: null })}>
              {t("COMMIT_PAGE.RESTORE_ALL")}
            </Button>
            {canRollback && (
              <Button size="sm" variant="outline" onClick={() => setIsRollbackOpen(true)}>
                {t("COMMIT_PAGE.ROLLBACK", { commit: shortId(settings?.previousCommitId) })}
              </Button>
            )}
          </div>
        </div>

        <Card>
          <CardContent className="flex flex-col gap-4 p-5">
            <div className="flex flex-wrap items-center gap-3 text-sm">
              <code className="font-mono font-semibold text-primary">{shortId(commit.id)}</code>
              <span className="font-medium">{commit.message}</span>
              <span className="text-xs text-medium-emphasis">
                {[commit.authorEmail ?? commit.authorId, formatRelativeTime(commit.createdAt), commit.id === live ? t("HISTORY.LIVE") : t("COMMIT_PAGE.NOT_DEPLOYED")].join(" · ")}
              </span>
            </div>
            <div className="flex flex-wrap items-center gap-2 text-xs">
              <span className="text-medium-emphasis">{t("COMMIT_PAGE.COMPARE_WITH")}</span>
              <Select value={compare} onValueChange={setCompare}>
                <SelectTrigger className="h-8 w-64" aria-label={t("COMMIT_PAGE.COMPARE_WITH")}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={PARENT}>{commit.parentId ? t("COMMIT_PAGE.PARENT", { id: shortId(commit.parentId) }) : t("COMMIT_PAGE.NOTHING")}</SelectItem>
                  {live && live !== commit.id && live !== commit.parentId && <SelectItem value={live}>{t("COMMIT_PAGE.LIVE", { id: shortId(live) })}</SelectItem>}
                </SelectContent>
              </Select>
            </div>
            {diff.isLoading && <Skeleton className="h-40 w-full" />}
            {!diff.isLoading && (
              <div className="grid gap-4 lg:grid-cols-[minmax(0,320px)_minmax(0,1fr)]">
                <div className="flex flex-col gap-2">
                  <span className="text-xs font-semibold">{t("COMMIT_PAGE.FILES_CHANGED", { count: entries.length })}</span>
                  <ChangeList files={files} conflicts={[]} diff={entries} active={shown?.path ?? null} onOpen={setActive} />
                </div>
                {shown && (
                  <div className="flex min-w-0 flex-col overflow-hidden rounded-md border">
                    <div className="flex flex-wrap items-center justify-between gap-2 border-b bg-surface-app pr-3">
                      <span className="truncate border-b-2 border-primary px-4 py-2.5 font-mono text-xs font-semibold text-primary">{shown.path}</span>
                      <div className="flex items-center gap-2">
                        <div className="inline-flex h-7 items-center rounded-md bg-muted p-0.5 text-xs">
                          {[false, true].map((value) => (
                            <button
                              key={String(value)}
                              type="button"
                              className={cn("h-6 rounded-sm px-2.5 text-muted-foreground", sideBySide === value && "bg-background text-foreground shadow-sm")}
                              onClick={() => setSideBySide(value)}
                            >
                              {value ? t("COMMIT.SIDE_BY_SIDE") : t("COMMIT.INLINE")}
                            </button>
                          ))}
                        </div>
                        <Button size="sm" variant="outline" className="h-7" onClick={() => setRestoring({ path: shown.path })}>
                          {t("COMMIT_PAGE.RESTORE_FILE")}
                        </Button>
                      </div>
                    </div>
                    <div className="h-[420px]">
                      <WorkspaceDiff original={shown.oldContent ?? ""} modified={shown.newContent ?? ""} language={languageOf(shown.path)} sideBySide={sideBySide} />
                    </div>
                  </div>
                )}
              </div>
            )}
            <p className="text-xs text-medium-emphasis">{t("COMMIT_PAGE.NOTE")}</p>
          </CardContent>
        </Card>
      </section>
      {restoring && <RestoreDialog commitId={commitId} path={restoring.path} onClose={() => setRestoring(null)} />}
      {isRollbackOpen && live && settings?.previousCommitId && (
        <RollbackDialog liveCommit={live} previousCommit={settings.previousCommitId} onClose={() => setIsRollbackOpen(false)} />
      )}
    </div>
  );
};
