import { useMemo, useState } from "react";
import { Link, useLocation, useNavigate, useParams } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Loader2, Save, Trash2 } from "lucide-react";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Input } from "@/components/ui-kits/input/input";
import { Label } from "@/components/ui-kits/label/label";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { LogicPageFallback } from "@/modules/logic/components/page-fallback";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { CommitDeployButtons } from "@/modules/logic/function-app/components/app-header-actions/app-header-actions";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { MatchPreview } from "@/modules/logic/function-app/components/middleware/match-preview";
import { PhaseBadges } from "@/modules/logic/function-app/components/middleware/phase-badges";
import { RuleEditor } from "@/modules/logic/function-app/components/middleware/rule-editor";
import { PHASE_KEYS } from "@/modules/logic/function-app/components/new-file-dialog/new-file-dialog";
import { useAppModel } from "@/modules/logic/function-app/hooks/use-app-model";
import { useSettingsDraft } from "@/modules/logic/function-app/hooks/use-settings-draft";
import { useDeleteFiles } from "@/modules/logic/function-app/hooks/use-workspace";
import { MIDDLEWARE_PHASES, type IMiddlewareSettings, type MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";
import { sortMiddleware } from "@/modules/logic/function-app/utils/middleware-match";
import { parseMiddlewareSettings, pruneEmpty, serializeSettings } from "@/modules/logic/function-app/utils/settings-files";
import { middlewareFile, middlewareSettingsFile, presentFiles } from "@/modules/logic/function-app/utils/workspace";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

const PHASE_HINT_KEYS: Record<MiddlewarePhase, string> = {
  before: "MIDDLEWARE.BEFORE_HINT",
  after: "MIDDLEWARE.AFTER_HINT",
  error: "MIDDLEWARE.ERROR_HINT",
};

const parse = (text: string | undefined) => parseMiddlewareSettings(text);

/** One middleware: its order, phases and "Runs when" rules, with a live preview of the functions it reaches. */
export const MiddlewarePage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { name = "" } = useParams();
  const { pathname } = useLocation();
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { workspace, snapshot, functions, middleware, isLoading } = useAppModel();
  const settingsPath = middlewareSettingsFile(name);
  const draft = useSettingsDraft<IMiddlewareSettings>(settingsPath, snapshot.get(settingsPath), parse, serializeSettings);
  const deleteFiles = useDeleteFiles();
  const [isCommitOpen, setIsCommitOpen] = useState(false);
  const row = middleware.find((item) => item.entry.name === name && !item.deleted);
  const tagsInUse = useMemo(() => [...new Set(functions.flatMap((fn) => fn.tags))].sort((a, b) => a.localeCompare(b)), [functions]);

  if (isLoading) return <LogicPageFallback />;
  if (!row) {
    return (
      <Card className="m-6">
        <CardContent className="flex flex-col items-center gap-3 py-14 text-center">
          <p className="text-sm font-semibold">{t("MIDDLEWARE.NOT_FOUND")}</p>
          <Link to={scoped(FUNCTION_APP_ROUTES.MIDDLEWARE_LIST)} className="text-xs font-semibold text-primary hover:underline">
            {t("MIDDLEWARE.LIST_TITLE")}
          </Link>
        </CardContent>
      </Card>
    );
  }

  const value = draft.value;
  const entry = { name, ...value };
  const all = sortMiddleware(middleware.filter((item) => !item.deleted).map((item) => (item.entry.name === name ? entry : item.entry)));

  const save = async () => {
    try {
      if (await draft.save()) showSuccessToast({ description: t("FILES.SAVED") });
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
    }
  };

  const remove = async () => {
    if (!workspace) return;
    const existing = new Set(presentFiles(workspace).map((file) => file.path));
    const paths = [middlewareFile(name), settingsPath].filter((path) => existing.has(path));
    try {
      await deleteFiles.mutateAsync({ paths, expectedVersion: workspace.version });
      navigate(scoped(FUNCTION_APP_ROUTES.MIDDLEWARE_LIST));
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("DELETE.FAILED") });
    }
  };

  const togglePhase = (phase: MiddlewarePhase, checked: boolean) => {
    const phases = checked ? MIDDLEWARE_PHASES.filter((p) => p === phase || value.phases.includes(p)) : value.phases.filter((p) => p !== phase);
    if (phases.length) draft.patch({ phases });
  };

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={{ ...FUNCTION_APP_CRUMBS, [pathname]: name }} />
      </div>
      <section className="flex flex-col gap-6 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{name}</h1>
            <p className="mt-1 text-sm text-medium-emphasis">{t("MIDDLEWARE.SUBTITLE")}</p>
            <p className="mt-2 flex items-center gap-2 text-xs text-medium-emphasis">
              {row.mark && <ChangeMark mark={row.mark} />}
              {row.mark && <span>{row.mark === "A" ? t("FILES.NEW_NOT_COMMITTED") : t("FILES.CHANGED_NOT_COMMITTED")}</span>}
              <span>{t("MIDDLEWARE.TYPESCRIPT")}</span>
            </p>
          </div>
          <div className="flex flex-wrap gap-2">
            <Button size="sm" variant="outline" className="gap-1.5" onClick={() => remove()} disabled={deleteFiles.isPending}>
              <Trash2 className="h-3.5 w-3.5" />
              {t("TABLE.DELETE")}
            </Button>
            <Button size="sm" variant="outline" className="gap-1.5" onClick={() => save()} disabled={!draft.isDirty || draft.isSaving}>
              {draft.isSaving ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Save className="h-3.5 w-3.5" />}
              {t("common:SAVE")}
            </Button>
            <CommitDeployButtons
              commitOpen={isCommitOpen}
              onCommitOpenChange={setIsCommitOpen}
              showDeploy={false}
              primaryCommit
              onBeforeCommit={async () => (draft.isDirty ? draft.save() : true)}
            />
          </div>
        </div>

        <div className="grid items-start gap-4 xl:grid-cols-[minmax(0,1fr)_420px]">
          <Card>
            <CardContent className="flex flex-col gap-5 p-5">
              <div className="grid gap-4 md:grid-cols-3">
                <div className="space-y-1.5">
                  <Label className="text-xs">{t("CONFIG.NAME")}</Label>
                  <Input value={name} readOnly className="font-mono" aria-label={t("CONFIG.NAME")} />
                </div>
                <div className="space-y-1.5">
                  <Label className="text-xs">{t("MIDDLEWARE.FILE")}</Label>
                  <div className="flex h-9 items-center justify-between gap-2 rounded-md border px-3">
                    <code className="truncate font-mono text-xs">{middlewareFile(name)}</code>
                    <Link
                      to={`${scoped(FUNCTION_APP_ROUTES.LIST)}?tab=files&file=${encodeURIComponent(middlewareFile(name))}&mode=edit`}
                      className="shrink-0 text-xs font-semibold text-primary hover:underline"
                    >
                      {t("MIDDLEWARE.OPEN_CODE")}
                    </Link>
                  </div>
                </div>
                <div className="space-y-1.5">
                  <Label htmlFor="fa-mw-order" className="text-xs">
                    {t("MIDDLEWARE.ORDER")}
                  </Label>
                  <Input
                    id="fa-mw-order"
                    type="number"
                    step={1}
                    value={value.order}
                    onChange={(event) => {
                      const order = Number(event.target.value);
                      if (Number.isInteger(order)) draft.patch({ order });
                    }}
                  />
                </div>
              </div>
              <div className="flex flex-col gap-2">
                <Label className="text-xs">{t("NEW_FILE.PHASES")}</Label>
                <div className="flex flex-wrap gap-6">
                  {MIDDLEWARE_PHASES.map((phase) => (
                    <label key={phase} htmlFor={`fa-mw-phase-${phase}`} className="flex items-start gap-2 text-sm">
                      <Checkbox id={`fa-mw-phase-${phase}`} className="mt-0.5" checked={value.phases.includes(phase)} onCheckedChange={(checked) => togglePhase(phase, checked === true)} />
                      <span className="flex flex-col">
                        <span>{t(PHASE_KEYS[phase])}</span>
                        <span className="text-xs text-medium-emphasis">{t(PHASE_HINT_KEYS[phase])}</span>
                      </span>
                    </label>
                  ))}
                </div>
              </div>
              <RuleEditor
                match={value.match ?? {}}
                onChange={(match) => draft.patch({ match: pruneEmpty(match as Record<string, unknown>) })}
                functionNames={functions.map((fn) => fn.name)}
                tagsInUse={tagsInUse}
              />
            </CardContent>
          </Card>
          <MatchPreview entry={entry} functions={functions} all={all} />
        </div>

        <Card>
          <CardContent className="flex flex-col gap-3 p-5">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex flex-col gap-0.5">
                <span className="text-base font-semibold">{t("MIDDLEWARE.ORDER_ALL")}</span>
                <span className="text-xs text-medium-emphasis">{t("MIDDLEWARE.ORDER_ALL_HINT")}</span>
              </div>
              <Link to={scoped(FUNCTION_APP_ROUTES.MIDDLEWARE_LIST)} className="text-xs font-semibold text-primary hover:underline">
                {t("MIDDLEWARE.OPEN_LIST")}
              </Link>
            </div>
            <ol className="flex flex-wrap gap-2 text-sm">
              <li className="flex items-center gap-2 rounded-md border px-3 py-1.5">
                <code className="font-mono text-xs">0</code>
                <span>{t("CONFIG.PLATFORM_AUTH")}</span>
                <PhaseBadges phases={["before"]} />
              </li>
              {all.map((item) => (
                <li key={item.name} className={item.name === name ? "flex items-center gap-2 rounded-md border border-primary px-3 py-1.5" : "flex items-center gap-2 rounded-md border px-3 py-1.5"}>
                  <code className="font-mono text-xs">{item.order}</code>
                  <span>{item.name}</span>
                  <PhaseBadges phases={item.phases} />
                </li>
              ))}
            </ol>
          </CardContent>
        </Card>
      </section>
    </div>
  );
};
