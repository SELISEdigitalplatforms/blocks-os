import { useState } from "react";
import { Link, useLocation, useNavigate, useParams } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Download } from "lucide-react";
import PageBreadcrumb from "@/components/breadcrumb/breadcrumb";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import { FUNCTION_APP_CRUMBS, FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { DeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-dialog";
import { DeployStepsList } from "@/modules/logic/function-app/components/deploy-dialog/deploy-steps-list";
import { DeployLabelBadge } from "@/modules/logic/function-app/pages/deploys-page/deploys-page";
import { useBuild, useDeployRecord, useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useCommit } from "@/modules/logic/function-app/hooks/use-workspace";
import type { IBuildFinding } from "@/modules/logic/function-app/types/function-app.types";
import { deployLabel, durationOf, recordFromHistory, reportOf, sbomComponents } from "@/modules/logic/function-app/utils/deploy-history";
import { deployProblems, deploySteps, isPackageProblem } from "@/modules/logic/function-app/utils/deploy-steps";
import { formatAbsoluteTime, formatDuration, formatRelativeTime } from "@/modules/logic/functions/utils/format";

const SBOM_SHOWN = 40;

const TITLE_KEYS: Record<string, string> = {
  failed: "DEPLOY_DETAIL.TITLE_FAILED",
  live: "DEPLOY_DETAIL.TITLE_LIVE",
  running: "DEPLOY_DETAIL.TITLE_RUNNING",
};

/** Saves the build log as a text file. */
export const downloadText = (name: string, text: string) => {
  const url = URL.createObjectURL(new Blob([text], { type: "text/plain" }));
  const link = document.createElement("a");
  link.href = url;
  link.download = name;
  link.click();
  URL.revokeObjectURL(url);
};

const ProblemCard = ({ finding, onOpenPackages }: { finding: IBuildFinding; onOpenPackages: () => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex flex-col gap-1.5 rounded-md border border-red-200 bg-red-50 px-4 py-3 text-sm">
      <code className="font-mono text-xs font-semibold text-red-800">{[finding.code, finding.where].filter(Boolean).join(" · ")}</code>
      <p>{finding.message}</p>
      {finding.fix && <p className="text-medium-emphasis">{t("DEPLOY.FIX", { fix: finding.fix })}</p>}
      {isPackageProblem(finding.code) && (
        <div>
          <Button size="sm" onClick={onOpenPackages}>
            {t("DEPLOY.OPEN_PACKAGES")}
          </Button>
        </div>
      )}
    </div>
  );
};

/** One past deploy: outcome, steps, problems with their fix, the build log (download) and the image's packages. */
export const DeployDetailPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { deployId = "" } = useParams();
  const { pathname } = useLocation();
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { data: settings } = useFunctionAppSettings();
  const { data: deploys, isLoading } = useDeploys(50);
  const entry = deploys?.items.find((item) => item.deployId === deployId);
  const { data: live } = useDeployRecord(deployId);
  const { data: build, isError: buildGone } = useBuild(entry?.buildId ?? live?.buildId);
  const { data: commit } = useCommit(entry?.commitId);
  const [redeploy, setRedeploy] = useState(false);

  if (isLoading) return <Skeleton className="m-6 h-64" />;
  if (!entry) {
    return (
      <Card className="m-6">
        <CardContent className="flex flex-col items-center gap-3 py-14 text-center">
          <p className="text-sm font-semibold">{t("DEPLOY_DETAIL.NOT_FOUND")}</p>
          <Link to={scoped(FUNCTION_APP_ROUTES.DEPLOYS)} className="text-xs font-semibold text-primary hover:underline">
            {t("DEPLOY_DETAIL.ALL")}
          </Link>
        </CardContent>
      </Card>
    );
  }

  const label = deployLabel(entry, settings);
  const record = live?.status ? { ...live, report: live.report ?? reportOf(build) ?? undefined } : recordFromHistory(entry, build);
  const problems = deployProblems(record);
  const report = reportOf(build) ?? record.report ?? null;
  const scan = [...(report?.errors ?? []), ...(report?.warnings ?? [])].filter((finding) => finding.code.startsWith("FN_SCA_") || finding.code.startsWith("FN_PKG_"));
  const components = sbomComponents(build?.sbomJson);
  const logLines = build?.log ? build.log.split("\n").length : 0;
  const openPackages = () => navigate(scoped(FUNCTION_APP_ROUTES.PACKAGES));

  return (
    <div className="flex flex-col">
      <div className="px-6 pb-2 pt-4">
        <PageBreadcrumb breadcrumbIndex={3} customTitles={{ ...FUNCTION_APP_CRUMBS, [pathname]: shortId(entry.commitId) }} />
      </div>
      <section className="flex flex-col gap-5 px-6 pb-8">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-bold tracking-tight">{t(TITLE_KEYS[label] ?? "DEPLOY_DETAIL.TITLE_OTHER")}</h1>
            {label === "failed" && settings?.deployedCommitId && (
              <p className="mt-1 text-sm text-medium-emphasis">{t("DEPLOY_DETAIL.LIVE_STILL", { commit: shortId(settings.deployedCommitId) })}</p>
            )}
            <p className="mt-2 flex flex-wrap items-center gap-2 text-xs text-medium-emphasis">
              <DeployLabelBadge label={label} />
              <code className="font-mono font-semibold text-primary">{shortId(entry.commitId)}</code>
              <span>{commit?.message}</span>
              <span>·</span>
              <span>{entry.requestedBy}</span>
              <span>·</span>
              <span title={formatAbsoluteTime(entry.requestedAt)}>{formatRelativeTime(entry.requestedAt)}</span>
              <span>·</span>
              <span>{formatDuration(durationOf(entry))}</span>
            </p>
          </div>
          <div className="flex gap-2">
            <Button size="sm" variant="outline" asChild>
              <Link to={scoped(FUNCTION_APP_ROUTES.DEPLOYS)}>{t("DEPLOY_DETAIL.ALL")}</Link>
            </Button>
            {entry.commitId && label !== "running" && (
              <Button size="sm" onClick={() => setRedeploy(true)}>
                {t("DEPLOY_DETAIL.AGAIN")}
              </Button>
            )}
          </div>
        </div>

        <div className="grid items-start gap-4 xl:grid-cols-[320px_minmax(0,1fr)]">
          <Card>
            <CardContent className="flex flex-col gap-3 p-5">
              <span className="text-base font-semibold">{t("DEPLOY.STEPS")}</span>
              <DeployStepsList steps={deploySteps(record)} />
            </CardContent>
          </Card>
          <div className="flex min-w-0 flex-col gap-4">
            {label === "failed" && problems.map((finding) => <ProblemCard key={`${finding.code}-${finding.where}`} finding={finding} onOpenPackages={openPackages} />)}
            <Card>
              <CardContent className="flex flex-col gap-2 p-5">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <span className="text-base font-semibold">
                    {t("DEPLOY_DETAIL.LOG")} <span className="text-xs font-normal text-medium-emphasis">{t("DEPLOY_DETAIL.LOG_LINES", { count: logLines })}</span>
                  </span>
                  <Button size="sm" variant="outline" className="gap-1.5" disabled={!build?.log} onClick={() => build?.log && downloadText(`deploy-${shortId(entry.commitId) || entry.deployId}.log`, build.log)}>
                    <Download className="h-3.5 w-3.5" />
                    {t("DEPLOY_DETAIL.DOWNLOAD")}
                  </Button>
                </div>
                {build?.log ? (
                  <pre className="max-h-96 overflow-auto rounded-md bg-surface-app p-3 font-mono text-xs leading-5">{build.log}</pre>
                ) : (
                  <p className="text-xs text-medium-emphasis">{buildGone ? t("DEPLOY_DETAIL.LOG_GONE") : t("DEPLOY_DETAIL.NO_LOG")}</p>
                )}
              </CardContent>
            </Card>
            <Card>
              <CardContent className="p-5">
                <Tabs defaultValue="scan" className="flex flex-col gap-3">
                  <TabsList className="h-[42px] w-max bg-blocks-primary-shades-300">
                    <TabsTrigger value="scan" className="h-8 gap-2 px-4 text-sm">
                      {t("DEPLOY_DETAIL.SCAN")} <span className="text-[10px] text-low-emphasis">{scan.length}</span>
                    </TabsTrigger>
                    <TabsTrigger value="sbom" className="h-8 gap-2 px-4 text-sm">
                      {t("DEPLOY_DETAIL.SBOM")} <span className="text-[10px] text-low-emphasis">{components.length}</span>
                    </TabsTrigger>
                  </TabsList>
                  <TabsContent value="scan" className="mt-0">
                    {scan.length === 0 && <p className="text-xs text-medium-emphasis">{t("DEPLOY_DETAIL.NO_FINDINGS")}</p>}
                    <ul className="flex flex-col divide-y rounded-md border">
                      {scan.map((finding) => (
                        <li key={`${finding.code}-${finding.where}`} className="flex flex-col gap-0.5 px-3 py-2 text-xs">
                          <span className="flex items-center gap-2">
                            <Badge variant="error" className="rounded-md px-1.5 py-0 text-[10px]">
                              {finding.code}
                            </Badge>
                            <code className="font-mono">{finding.where}</code>
                          </span>
                          <span>{finding.message}</span>
                          {finding.fix && <span className="text-medium-emphasis">{t("DEPLOY.FIX", { fix: finding.fix })}</span>}
                        </li>
                      ))}
                    </ul>
                  </TabsContent>
                  <TabsContent value="sbom" className="mt-0 flex flex-col gap-2">
                    {components.length === 0 && <p className="text-xs text-medium-emphasis">{t("DEPLOY_DETAIL.NO_SBOM")}</p>}
                    <div className="flex flex-wrap gap-1.5">
                      {components.slice(0, SBOM_SHOWN).map((item) => (
                        <Badge key={`${item.name}@${item.version}`} variant="secondary" className="rounded-md font-mono">
                          {`${item.name}@${item.version}`}
                        </Badge>
                      ))}
                      {components.length > SBOM_SHOWN && <span className="text-xs text-medium-emphasis">{t("DEPLOY_DETAIL.MORE", { count: components.length - SBOM_SHOWN })}</span>}
                    </div>
                  </TabsContent>
                </Tabs>
              </CardContent>
            </Card>
          </div>
        </div>
      </section>
      {redeploy && entry.commitId && <DeployDialog commitId={entry.commitId} previousLive={settings?.deployedCommitId ?? null} onClose={() => setRedeploy(false)} />}
    </div>
  );
};
