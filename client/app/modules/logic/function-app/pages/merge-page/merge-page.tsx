import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { CheckCircle2, Loader2 } from "lucide-react";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { LogicPageFallback } from "@/modules/logic/components/page-fallback";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { WorkspaceEditor } from "@/modules/logic/function-app/components/workspace-editor/workspace-editor";
import { useSaveFile, useWorkspace, useWorkspaceFile } from "@/modules/logic/function-app/hooks/use-workspace";
import { conflictCount, parseConflicts, resolveAll, sideText, type Side } from "@/modules/logic/function-app/utils/conflict-markers";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { languageOf } from "@/modules/logic/function-app/utils/workspace";

const SIDE_KEYS: Record<Side, string> = { theirs: "MERGE.THEIRS", base: "MERGE.BASE", yours: "MERGE.YOURS" };

const SidePane = ({ side, text, action }: { side: Side; text: string; action?: { label: string; onClick: () => void } }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card className="flex min-w-0 flex-col overflow-hidden">
      <div className="flex items-center justify-between gap-2 border-b bg-surface-app px-3 py-2">
        <span className="text-xs font-semibold">{t(SIDE_KEYS[side])}</span>
        {action && (
          <Button size="sm" variant="outline" className="h-7" onClick={action.onClick}>
            {action.label}
          </Button>
        )}
      </div>
      <pre className="max-h-64 min-h-[120px] overflow-auto p-3 font-mono text-xs leading-5">{text}</pre>
    </Card>
  );
};

/** One conflicted file: the three sides, a result to edit, and "Mark resolved" once no markers are left. */
const ConflictFile = ({ path, version, onResolved }: { path: string; version: number; onResolved: () => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const hash = workspace?.files.find((file) => file.path === path)?.hash;
  const merged = useWorkspaceFile(path, { hash });
  const save = useSaveFile();
  const [result, setResult] = useState<{ path: string; text: string } | null>(null);
  if (merged.isLoading) return <LogicPageFallback />;
  const original = merged.data?.content ?? "";
  const parts = parseConflicts(original);
  const text = result?.path === path ? result.text : original;
  const open = conflictCount(text);
  const set = (next: string) => setResult({ path, text: next });

  const markResolved = async () => {
    try {
      await save.mutateAsync({ path, content: text, expectedVersion: version });
      setResult(null);
      onResolved();
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
    }
  };

  return (
    <div className="flex flex-col gap-4">
      <div className="grid gap-3 lg:grid-cols-3">
        <SidePane side="theirs" text={sideText(parts, "theirs")} action={{ label: t("MERGE.TAKE_THEIRS"), onClick: () => set(resolveAll(parts, "theirs")) }} />
        <SidePane side="base" text={sideText(parts, "base")} />
        <SidePane side="yours" text={sideText(parts, "yours")} action={{ label: t("MERGE.TAKE_MINE"), onClick: () => set(resolveAll(parts, "yours")) }} />
      </div>
      <Card className="flex flex-col overflow-hidden">
        <div className="flex flex-wrap items-center justify-between gap-2 border-b bg-surface-app px-3 py-2">
          <span className="text-xs font-semibold">{t("MERGE.RESULT")}</span>
          <div className="flex gap-2">
            <Button size="sm" variant="outline" className="h-7" onClick={() => set(resolveAll(parts, "both"))}>
              {t("MERGE.TAKE_BOTH")}
            </Button>
            <Button size="sm" variant="outline" className="h-7" onClick={() => setResult(null)}>
              {t("MERGE.RESET")}
            </Button>
          </div>
        </div>
        <div className="h-[360px]">
          <WorkspaceEditor path={`merge/${path}`} language={languageOf(path)} value={text} onChange={set} ariaLabel={t("MERGE.RESULT")} />
        </div>
        <div className="flex flex-wrap items-center justify-between gap-2 border-t bg-surface-app px-3 py-2 text-xs">
          <span className={cn("flex items-center gap-1.5", open ? "text-warning-800" : "text-green-700")}>
            {!open && <CheckCircle2 className="h-3.5 w-3.5" />}
            {open ? t("MERGE.MARKERS_LEFT", { count: open }) : t("MERGE.NO_MARKERS")}
          </span>
          <Button size="sm" className="gap-1.5" onClick={() => markResolved()} disabled={open > 0 || save.isPending}>
            {save.isPending && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
            {t("MERGE.MARK_RESOLVED")}
          </Button>
        </div>
      </Card>
    </div>
  );
};

/** "Resolve conflict": the files a commit could not merge, one at a time. */
export const MergePage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { data: workspace, isLoading } = useWorkspace();
  const [index, setIndex] = useState(0);
  if (isLoading || !workspace) return <LogicPageFallback />;
  const conflicts = workspace.conflicts;
  const back = `${scoped(FUNCTION_APP_ROUTES.LIST)}?tab=files`;

  if (conflicts.length === 0) {
    return (
      <Card className="m-6">
        <CardContent className="flex flex-col items-center gap-3 py-14 text-center">
          <CheckCircle2 className="h-8 w-8 text-success" />
          <p className="text-sm font-semibold">{t("MERGE.NONE")}</p>
          <Link to={back} className="text-xs font-semibold text-primary hover:underline">
            {t("MIDDLEWARE.BACK_TO_FILES")}
          </Link>
        </CardContent>
      </Card>
    );
  }

  const current = Math.min(index, conflicts.length - 1);
  const path = conflicts[current];
  const onResolved = () => {
    showSuccessToast({ description: t("MERGE.RESOLVED", { path }) });
    if (conflicts.length <= 1) navigate(back);
  };

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex flex-col gap-5 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t("MERGE.TITLE")}</h1>
            <p className="mt-1 text-sm text-medium-emphasis">{t("MERGE.SUBTITLE")}</p>
            <p className="mt-2 flex items-center gap-2 text-xs text-medium-emphasis">
              <ChangeMark mark="C" />
              <code className="font-mono">{path}</code>
              <span>{t("MERGE.FILE_OF", { index: current + 1, count: conflicts.length })}</span>
            </p>
          </div>
          <div className="flex gap-2">
            {conflicts.length > 1 && (
              <Button size="sm" variant="outline" onClick={() => setIndex((current + 1) % conflicts.length)}>
                {t("MERGE.NEXT_FILE")}
              </Button>
            )}
            <Button size="sm" variant="outline" asChild>
              <Link to={back}>{t("common:CANCEL")}</Link>
            </Button>
          </div>
        </div>
        <p className="rounded-md border border-warning-200 bg-warning-50 px-4 py-3 text-sm text-warning-800">
          {t("MERGE.EXPLAIN", { head: shortId(workspace.headCommitId) })}
        </p>
        <ConflictFile key={path} path={path} version={workspace.version} onResolved={onResolved} />
      </section>
    </div>
  );
};
