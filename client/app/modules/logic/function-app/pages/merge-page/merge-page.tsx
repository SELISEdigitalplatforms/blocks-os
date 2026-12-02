import { useState, type CSSProperties } from "react";
import { Link, useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { CheckCircle2 } from "lucide-react";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { LogicPageFallback } from "@/modules/logic/components/page-fallback";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { MergeEditor } from "@/modules/logic/function-app/components/scm/merge-editor";
import { themeCssVars } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import "@/modules/logic/function-app/components/workbench/workbench.css";

/** "Resolve conflict" (older link): the files a merge left with conflicts, one at a time, in the merge editor. */
export const MergePage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { theme } = useWorkbenchTheme();
  const { data: workspace, isLoading } = useWorkspace();
  const [index, setIndex] = useState(0);
  if (isLoading || !workspace) return <LogicPageFallback />;
  const conflicts = workspace.conflicts;
  const back = scoped(FUNCTION_APP_ROUTES.LIST);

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
  const onDone = () => {
    if (conflicts.length <= 1) navigate(back);
  };

  return (
    <div className="flex h-[calc(100dvh-60px)] flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex min-h-0 flex-1 flex-col gap-3 px-6 pb-6">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t("MERGE.TITLE")}</h1>
            <p className="mt-1 text-xs text-medium-emphasis">{t("MERGE.FILE_OF", { index: current + 1, count: conflicts.length })}</p>
          </div>
          {conflicts.length > 1 && (
            <Button size="sm" variant="outline" onClick={() => setIndex((current + 1) % conflicts.length)}>
              {t("MERGE.NEXT_FILE")}
            </Button>
          )}
        </div>
        <div className="wb min-h-[480px] flex-1" style={themeCssVars(theme) as CSSProperties} data-theme={theme.id}>
          <MergeEditor key={path} path={path} onDone={onDone} onCancel={() => navigate(back)} />
        </div>
      </section>
    </div>
  );
};
