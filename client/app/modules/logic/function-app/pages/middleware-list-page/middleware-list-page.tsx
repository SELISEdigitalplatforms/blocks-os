import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { ArrowDown, ArrowUp, Plus } from "lucide-react";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { CommitDeployButtons } from "@/modules/logic/function-app/components/app-header-actions/app-header-actions";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { Segmented } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { PhaseBadges } from "@/modules/logic/function-app/components/middleware/phase-badges";
import { ruleSummary } from "@/modules/logic/function-app/components/middleware/rule-summary";
import { NewFileDialog } from "@/modules/logic/function-app/components/new-file-dialog/new-file-dialog";
import { useAppModel, type IMiddlewareRow } from "@/modules/logic/function-app/hooks/use-app-model";
import { useSaveFiles } from "@/modules/logic/function-app/hooks/use-workspace";
import type { MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";
import { appliesTo, sortMiddleware } from "@/modules/logic/function-app/utils/middleware-match";
import { parseMiddlewareSettings, serializeSettings } from "@/modules/logic/function-app/utils/settings-files";
import { middlewareNameOf, middlewareSettingsFile } from "@/modules/logic/function-app/utils/workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

type PhaseFilter = "all" | MiddlewarePhase;

/**
 * New orders after moving one middleware up or down: positions 1..n in the new sequence, written only to the files
 * whose order changes.
 */
export const reorderedFiles = (rows: IMiddlewareRow[], index: number, delta: -1 | 1, snapshot: ReadonlyMap<string, string>) => {
  const sorted = [...rows];
  const target = index + delta;
  if (target < 0 || target >= sorted.length) return [];
  [sorted[index], sorted[target]] = [sorted[target], sorted[index]];
  return sorted.flatMap((row, position) => {
    const order = position + 1;
    if (row.entry.order === order) return [];
    const path = middlewareSettingsFile(row.entry.name);
    return [{ path, content: serializeSettings({ ...parseMiddlewareSettings(snapshot.get(path)), order }) }];
  });
};

/** All middleware of the workspace in run order, with what each one matches and how many functions it reaches. */
export const MiddlewareListPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { workspace, snapshot, functions, middleware, isLoading } = useAppModel();
  const saveFiles = useSaveFiles();
  const [search, setSearch] = useState("");
  const [phase, setPhase] = useState<PhaseFilter>("all");
  const [isNewOpen, setIsNewOpen] = useState(false);
  const [isCommitOpen, setIsCommitOpen] = useState(false);

  const active = sortMiddleware(middleware.filter((row) => !row.deleted).map((row) => ({ ...row.entry, row }))).map((item) => item.row);
  const deleted = middleware.filter((row) => row.deleted);
  const matchesFilter = (row: IMiddlewareRow) =>
    row.entry.name.toLowerCase().includes(search.trim().toLowerCase()) && (phase === "all" || row.entry.phases.includes(phase));

  const move = async (index: number, delta: -1 | 1) => {
    if (!workspace) return;
    const files = reorderedFiles(active, index, delta, snapshot);
    if (!files.length) return;
    try {
      await saveFiles.mutateAsync({ files, expectedVersion: workspace.version });
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
    }
  };

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex flex-col gap-6 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t("MIDDLEWARE.LIST_TITLE")}</h1>
            <p className="mt-1 text-sm text-medium-emphasis">{t("MIDDLEWARE.LIST_SUBTITLE")}</p>
            <p className="mt-2 text-xs text-medium-emphasis">
              {t("MIDDLEWARE.COUNT", { count: active.length })}
              {deleted.length > 0 && ` · ${t("MIDDLEWARE.DELETED_COUNT", { count: deleted.length })}`}
            </p>
          </div>
          <div className="flex flex-wrap gap-2">
            <Button size="sm" variant="outline" asChild>
              <Link to={`${scoped(FUNCTION_APP_ROUTES.LIST)}?tab=files`}>{t("MIDDLEWARE.BACK_TO_FILES")}</Link>
            </Button>
            <CommitDeployButtons commitOpen={isCommitOpen} onCommitOpenChange={setIsCommitOpen} showDeploy={false} />
            <Button size="sm" className="gap-1.5" onClick={() => setIsNewOpen(true)}>
              <Plus className="h-3.5 w-3.5" />
              {t("MIDDLEWARE.NEW")}
            </Button>
          </div>
        </div>

        <Card>
          <CardHeader className="mb-2 flex flex-row flex-wrap items-center gap-3">
            <Input className="h-8 w-64" aria-label={t("MIDDLEWARE.SEARCH")} placeholder={t("MIDDLEWARE.SEARCH")} value={search} onChange={(event) => setSearch(event.target.value)} />
            <Segmented
              label={t("NEW_FILE.PHASES")}
              value={phase}
              onChange={setPhase}
              options={[
                { value: "all", label: t("RUNS.ALL") },
                { value: "before", label: t("PHASES.BEFORE") },
                { value: "after", label: t("PHASES.AFTER") },
                { value: "error", label: t("PHASES.ERROR") },
              ]}
            />
          </CardHeader>
          <CardContent className="flex flex-col gap-3">
            {isLoading ? (
              <Skeleton className="h-40 w-full" />
            ) : (
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead className="w-24">{t("MIDDLEWARE.ORDER")}</TableHead>
                    <TableHead>{t("CONFIG.NAME")}</TableHead>
                    <TableHead>{t("NEW_FILE.PHASES")}</TableHead>
                    <TableHead>{t("MIDDLEWARE.RUNS_WHEN")}</TableHead>
                    <TableHead>{t("MIDDLEWARE.APPLIES_TO")}</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  <TableRow>
                    <TableCell>
                      <code className="font-mono text-xs">0</code>
                    </TableCell>
                    <TableCell>
                      <code className="font-mono text-sm">{t("CONFIG.PLATFORM_AUTH")}</code>
                    </TableCell>
                    <TableCell>
                      <PhaseBadges phases={["before"]} />
                    </TableCell>
                    <TableCell className="text-xs text-medium-emphasis">{t("MIDDLEWARE.PLATFORM_RULE")}</TableCell>
                    <TableCell className="text-sm">{t("MIDDLEWARE.OF", { count: functions.length, total: functions.length })}</TableCell>
                  </TableRow>
                  {active.map((row, index) =>
                    matchesFilter(row) ? (
                      <TableRow key={row.entry.name} className="cursor-pointer" onClick={() => navigate(scoped(FUNCTION_APP_ROUTES.MIDDLEWARE(row.entry.name)))}>
                        <TableCell onClick={(event) => event.stopPropagation()}>
                          <div className="flex items-center gap-1">
                            <code className="w-6 font-mono text-xs">{row.entry.order}</code>
                            <Button variant="ghost" size="icon" className="h-6 w-6" aria-label={t("MIDDLEWARE.MOVE_UP", { name: row.entry.name })} disabled={index === 0 || saveFiles.isPending} onClick={() => move(index, -1)}>
                              <ArrowUp className="h-3 w-3" />
                            </Button>
                            <Button variant="ghost" size="icon" className="h-6 w-6" aria-label={t("MIDDLEWARE.MOVE_DOWN", { name: row.entry.name })} disabled={index === active.length - 1 || saveFiles.isPending} onClick={() => move(index, 1)}>
                              <ArrowDown className="h-3 w-3" />
                            </Button>
                          </div>
                        </TableCell>
                        <TableCell>
                          <span className="flex items-center gap-2">
                            <code className="font-mono text-sm">{row.entry.name}</code>
                            {row.mark && <ChangeMark mark={row.mark} />}
                          </span>
                        </TableCell>
                        <TableCell>
                          <PhaseBadges phases={row.entry.phases} />
                        </TableCell>
                        <TableCell className="max-w-[420px] text-xs text-medium-emphasis">{ruleSummary(row.entry.match, t)}</TableCell>
                        <TableCell className="text-sm">{t("MIDDLEWARE.OF", { count: appliesTo(row.entry, functions), total: functions.length })}</TableCell>
                      </TableRow>
                    ) : null,
                  )}
                  {deleted.map((row) => (
                    <TableRow key={`deleted-${row.entry.name}`} className="opacity-60">
                      <TableCell>
                        <code className="font-mono text-xs">—</code>
                      </TableCell>
                      <TableCell>
                        <span className="flex items-center gap-2">
                          <code className="font-mono text-sm line-through">{row.entry.name}</code>
                          <ChangeMark mark="D" />
                        </span>
                      </TableCell>
                      <TableCell>
                        <PhaseBadges phases={row.entry.phases} />
                      </TableCell>
                      <TableCell className="text-xs text-medium-emphasis">{ruleSummary(row.entry.match, t)}</TableCell>
                      <TableCell className="text-sm">—</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
            <p className="text-xs text-medium-emphasis">{t("MIDDLEWARE.ORDER_NOTE")}</p>
          </CardContent>
        </Card>
      </section>
      <NewFileDialog
        open={isNewOpen}
        onOpenChange={setIsNewOpen}
        middlewareOrders={active.map((row) => row.entry.order)}
        onCreated={(path) => {
          const name = middlewareNameOf(path);
          if (name) navigate(scoped(FUNCTION_APP_ROUTES.MIDDLEWARE(name)));
        }}
      />
    </div>
  );
};
