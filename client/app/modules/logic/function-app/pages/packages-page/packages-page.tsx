import { useMemo, useState } from "react";
import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { AlertTriangle } from "lucide-react";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { showErrorToast } from "@/hooks/use-toast";
import { LogicPageFallback } from "@/modules/logic/components/page-fallback";
import {
  FUNCTION_APP_CRUMBS,
  FUNCTION_APP_MODULE,
  FUNCTION_APP_ROUTES,
  WORKSPACE_PATHS,
} from "@/modules/logic/function-app/constants/function-app.constant";
import { CommitDeployButtons } from "@/modules/logic/function-app/components/app-header-actions/app-header-actions";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import { InstalledCard, packageOfWhere } from "@/modules/logic/function-app/components/packages/installed-card";
import { NpmSearchCard } from "@/modules/logic/function-app/components/packages/npm-search-card";
import { useDeployRecord, useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { packageUsage } from "@/modules/logic/function-app/hooks/use-packages";
import { useSaveFile, useWorkspaceFile } from "@/modules/logic/function-app/hooks/use-workspace";
import { useWorkspaceSnapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import type { INpmPackageHit } from "@/modules/logic/function-app/types/function-app.types";
import { isPackageProblem } from "@/modules/logic/function-app/utils/deploy-steps";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { parsePackages, writePackages } from "@/modules/logic/function-app/utils/package-json";
import { markOf } from "@/modules/logic/function-app/utils/workspace";

/** Package problems of the newest deploy, when it failed (a later good deploy means they are fixed). */
const usePackageProblems = () => {
  const { data: deploys } = useDeploys(5);
  const newest = deploys?.items[0];
  const { data: record } = useDeployRecord(newest?.status === "failed" ? newest.deployId : null);
  return (record?.report?.errors ?? []).filter((finding) => isPackageProblem(finding.code));
};

/** The tenant-wide npm package list (`package.json`): installed packages, their versions, and npm search. */
export const PackagesPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { workspace, snapshot, isLoading } = useWorkspaceSnapshot();
  const save = useSaveFile();
  const problems = usePackageProblems();
  const [isCommitOpen, setIsCommitOpen] = useState(false);
  const [focus, setFocus] = useState<string | null>(null);
  const packageText = snapshot.get(WORKSPACE_PATHS.PACKAGE_JSON);
  const packages = useMemo(() => parsePackages(packageText), [packageText]);
  const usage = useMemo(() => packageUsage(snapshot), [snapshot]);
  const packageFile = workspace?.files.find((file) => file.path === WORKSPACE_PATHS.PACKAGE_JSON);
  const base = useWorkspaceFile(WORKSPACE_PATHS.PACKAGE_JSON, {
    commitId: workspace?.baseCommitId,
    enabled: !!workspace?.baseCommitId && !!packageFile && packageFile.status !== "added",
  });
  const basePackages = parsePackages(base.data?.content);
  const added = new Set(Object.keys(packages).filter((name) => !Object.hasOwn(basePackages, name)));
  const mark = packageFile ? markOf(packageFile, workspace?.conflicts ?? []) : null;

  if (isLoading) return <LogicPageFallback />;

  const write = async (next: Record<string, string>) => {
    if (!workspace) return;
    try {
      await save.mutateAsync({ path: WORKSPACE_PATHS.PACKAGE_JSON, content: writePackages(packageText, next), expectedVersion: workspace.version });
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
    }
  };

  const add = (hit: INpmPackageHit) => write({ ...packages, [hit.name]: hit.version });
  const remove = (name: string) => {
    const next = { ...packages };
    delete next[name];
    return write(next);
  };

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={FUNCTION_APP_CRUMBS} />
      </div>
      <section className="flex flex-col gap-6 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t("PACKAGES.TITLE")}</h1>
            <p className="mt-1 text-sm text-medium-emphasis">{t("PACKAGES.SUBTITLE")}</p>
            <p className="mt-2 flex flex-wrap items-center gap-2 text-xs text-medium-emphasis">
              {mark && <ChangeMark mark={mark} />}
              {added.size > 0 && <span>{t("PACKAGES.ADDED_NOT_COMMITTED", { count: added.size })}</span>}
              <span>{t("PACKAGES.CHECKS_LINE")}</span>
            </p>
          </div>
          <div className="flex flex-wrap gap-2">
            <Button size="sm" variant="outline" asChild>
              <Link to={`${scoped(FUNCTION_APP_ROUTES.LIST)}?tab=files`}>{t("MIDDLEWARE.BACK_TO_FILES")}</Link>
            </Button>
            <CommitDeployButtons commitOpen={isCommitOpen} onCommitOpenChange={setIsCommitOpen} showDeploy={false} primaryCommit />
          </div>
        </div>

        {problems.map((problem) => (
          <div key={`${problem.code}-${problem.where}`} role="alert" className="flex flex-wrap items-center gap-3 rounded-md border border-red-200 bg-red-50 px-4 py-3 text-sm">
            <AlertTriangle className="h-4 w-4 shrink-0 text-error" />
            <div className="flex min-w-0 flex-1 flex-col gap-0.5">
              <code className="font-mono text-xs font-semibold text-red-800">
                {problem.code} · {problem.where}
              </code>
              <span className="text-high-emphasis">{problem.message}</span>
              {problem.fix && <span className="text-medium-emphasis">{t("DEPLOY.FIX", { fix: problem.fix })}</span>}
            </div>
            {Object.hasOwn(packages, packageOfWhere(problem.where)) && (
              <Button size="sm" onClick={() => setFocus(packageOfWhere(problem.where))}>
                {t("PACKAGES.CHANGE_VERSION_BUTTON")}
              </Button>
            )}
          </div>
        ))}

        <div className="grid items-start gap-4 xl:grid-cols-[minmax(0,1fr)_420px]">
          <div className="flex min-w-0 flex-col gap-4">
            <InstalledCard
              key={focus ?? "none"}
              packages={packages}
              added={added}
              usage={usage}
              problems={problems}
              onVersion={(name, version) => write({ ...packages, [name]: version })}
              onRemove={remove}
              isSaving={save.isPending}
              focus={focus}
            />
            <Card>
              <CardContent className="flex flex-col gap-2 p-5">
                <div className="flex items-center gap-2">
                  <code className="font-mono text-sm">{WORKSPACE_PATHS.PACKAGE_JSON}</code>
                  <Badge variant="secondary" className="rounded-md">
                    {t("PACKAGES.READ_ONLY")}
                  </Badge>
                  <span className="text-xs text-medium-emphasis">{t("PACKAGES.MADE_FROM_LIST")}</span>
                </div>
                <pre className="overflow-x-auto rounded-md bg-surface-app p-3 font-mono text-xs leading-relaxed">{writePackages(packageText, packages)}</pre>
              </CardContent>
            </Card>
          </div>
          <NpmSearchCard installed={packages} onAdd={add} isSaving={save.isPending} />
        </div>
      </section>
    </div>
  );
};
