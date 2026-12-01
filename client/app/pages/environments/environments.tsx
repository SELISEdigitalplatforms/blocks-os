import { PageHeader } from "@/components/page-header/page-header";
import { Badge } from "@/layouts/project-overview/project-badge";
import { SectionHeading } from "@/components/section-heading/section-heading";
import { projectText } from "@/layouts/project-overview/project-text";
import { parseAsBoolean, useQueryState } from "nuqs";
import { AddEnvironmentModal } from "@/components/environment-card/add-environment-modal";
import { EnvironmentCard } from "@/components/environment-card/environment-card";
import { EnvironmentMigrationWizard } from "@/components/environment-migration/environment-migration-wizard";
import { ProjectCardLoading } from "@/components/project-card/loading";
import { Button } from "@/layouts/project-overview/project-button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/components/ui-kits/tooltip/tooltip";
import { useNotificationListener } from "@/cross-modules/communication/hooks/use-notification-listener";
import { useGetMigrationStatus, useGetProjects } from "@/hooks/use-project";
import { showErrorToast } from "@/hooks/use-toast";
import {
  getMigrationNotificationOutcome,
  getMigrationStateForTarget,
} from "@/utils/migration-status";
import { useProjectPermissions } from "@/hooks/use-project-access";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import { ArrowRightLeft, CircleHelp, Plus } from "lucide-react";
import { useCallback, useEffect, useState } from "react";
import { Navigate, useNavigate } from "react-router";

const KEY_START_MIGRATION = "ENVIRONMENTS.START_MIGRATION";

const ProjectGroupLoading = () => (
  <main className="flex flex-1 flex-col gap-4 p-4 sm:mx-10 md:gap-6">
    <div className="mt-4">
      <div className="mb-8 flex flex-row items-center justify-between">
        <Skeleton className="h-8 w-40" />
        <div className="flex gap-4">
          <Skeleton className="h-10 w-32" />
          <Skeleton className="h-10 w-40" />
        </div>
      </div>
      <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
        {Array(8)
          .fill(1)
          .map((_, index) => (
            <ProjectCardLoading key={index} />
          ))}
      </div>
    </div>
  </main>
);
export const EnvironmentsPage = () => {
  const { t } = useT("os.environments");
  const groupId = useProjectStore().selectedTenantGroup;
  const { data: environmentList, isLoading } = useGetProjects({
    tenantGroupId: groupId ?? "",
    enabled: !!groupId,
  });
  // Reads standing from the project-access endpoint rather than People/Gets. That call was
  // only ever made for its isOwner flag, and it now needs the `people::view` grant — so a
  // contributor granted only environments would have been 403'd on a page that has nothing to
  // do with People.
  const { isOwner, can } = useProjectPermissions(groupId ?? undefined);
  const [addEnvModalOpen, setAddEnvModalOpen] = useState(false);
  const navigate = useNavigate();
  const [newEnv, setNewEnv] = useQueryState("newEnv", parseAsBoolean.withDefault(false));
  useEffect(() => {
    if (!newEnv || !environmentList || !isOwner || environmentList[0]?.projects.length >= 8) return;
    // eslint-disable-next-line react-hooks/set-state-in-effect -- open a modal requested by a URL command
    setAddEnvModalOpen(true);
    void setNewEnv(null);
  }, [newEnv, environmentList, isOwner, setNewEnv]);
  const { data: migrationStatus, refetch: refetchMigrationStatus } = useGetMigrationStatus(
    groupId as string,
  );
  const handleMigrationNotification = useCallback(
    (detail: unknown) => {
      // A push means the tracker changed, so re-read it. The spinner follows the tracker, and
      // a failed run also gets a toast, since nothing else tells the user it ended badly.
      void refetchMigrationStatus();
      const outcome = getMigrationNotificationOutcome(detail);
      if (outcome && !outcome.isSuccess) {
        showErrorToast({ errors: outcome.description ?? t("ENVIRONMENTS.MIGRATION_FAILED") });
      }
    },
    [refetchMigrationStatus, t],
  );
  useNotificationListener("EnvironmentDataMigration", handleMigrationNotification);
  const handleAddEnvModalClose = () => {
    setAddEnvModalOpen(false);
  };
  if (isLoading || !environmentList || !environmentList[0]?.projects[0]) {
    return <ProjectGroupLoading />;
  }
  // Creating an environment is owner-only and deliberately absent from the grant catalog:
  // provisioning one writes an owner row, so a contributor able to do it could widen their own
  // standing. Migration is delegable, so it is a grant like any other.
  const canAddEnvironment = environmentList && environmentList[0]?.projects?.length < 8 && isOwner;
  const canMigrate = can("environments", "migrate");
  // Counts the environments this user can open (the same list the wizard offers), so greyed-out
  // "Others" never make a single accessible environment look migratable.
  const accessibleEnvironmentCount = environmentList[0]?.projects?.length ?? 0;
  const canStartMigration = canMigrate && accessibleEnvironmentCount >= 2;
  return (
    <main className="flex flex-1 flex-col gap-4 p-6 md:gap-6">
      <div>
        <PageHeader
          title={t("ENVIRONMENTS.TITLE")}
          description={projectText("ENVIRONMENTS_DESCRIPTION")}
          titleSuffix={
            <Badge variant="secondary" className="shrink-0 text-[11px] font-medium">
              {t("ENVIRONMENTS.USED_OF_MAX", { used: environmentList[0]?.projects?.length ?? 0 })}
            </Badge>
          }
          actions={
            <>
              {" "}
              {canStartMigration && (
                <Button
                  variant="outline"
                  size="sm"
                  aria-label={t(KEY_START_MIGRATION)}
                  onClick={() => navigate("/app/data-migration")}
                  className="h-9 whitespace-nowrap text-sm"
                >
                  <ArrowRightLeft className="mr-2 h-4 w-4" />
                  <span className="hidden sm:inline">{t(KEY_START_MIGRATION)}</span>
                </Button>
              )}
              {canMigrate && !canStartMigration && (
                <TooltipProvider>
                  <Tooltip>
                    {/* A disabled button gets no pointer or focus events, so the focusable
                      wrapper is what opens the explanation. */}
                    <TooltipTrigger asChild>
                      <span
                        tabIndex={0}
                        data-testid="start-migration-disabled-trigger"
                        className="inline-flex"
                      >
                        <Button
                          variant="outline"
                          size="sm"
                          aria-label={t(KEY_START_MIGRATION)}
                          disabled
                          className="h-9 whitespace-nowrap text-sm"
                        >
                          <ArrowRightLeft className="mr-2 h-4 w-4" />
                          <span className="hidden sm:inline">{t(KEY_START_MIGRATION)}</span>
                        </Button>
                      </span>
                    </TooltipTrigger>
                    <TooltipContent className="border-none bg-neutral-500 text-white shadow-none">
                      {t("ENVIRONMENTS.ADD_ANOTHER_TO_MIGRATE")}
                    </TooltipContent>
                  </Tooltip>
                </TooltipProvider>
              )}
              {canAddEnvironment && (
                <Button
                  aria-label={t("ENVIRONMENTS.NEW_ENVIRONMENT")}
                  variant="default"
                  size="sm"
                  onClick={() => setAddEnvModalOpen(true)}
                  className="h-9 whitespace-nowrap text-sm"
                >
                  <Plus className="mr-2 h-4 w-4" />
                  <span className="hidden sm:inline">{t("ENVIRONMENTS.NEW_ENVIRONMENT")}</span>
                </Button>
              )}
            </>
          }
        />
        {environmentList[0]?.isShared && (
          <SectionHeading className="mb-3" title={t("ENVIRONMENTS.SHARED_WITH_YOU")} />
        )}
        <div className="grid grid-cols-1 gap-4 md:grid-cols-2 xl:grid-cols-3">
          {environmentList[0]?.projects?.map((project, index) => (
            <EnvironmentCard
              key={`shared-${project.itemId}`}
              index={index}
              project={project}
              isMigrationOngoing={
                getMigrationStateForTarget(migrationStatus, project.tenantId) === "in-progress"
              }
              isMigrationFailed={
                getMigrationStateForTarget(migrationStatus, project.tenantId) === "failed"
              }
            />
          ))}
        </div>
        {environmentList[0]?.isShared && environmentList[0]?.nonSharedProject?.length > 0 && (
          <>
            <SectionHeading className="mb-3 mt-8" title={t("ENVIRONMENTS.OTHERS")} />
            <div className="grid grid-cols-1 gap-4 md:grid-cols-2 xl:grid-cols-3">
              {environmentList[0]?.nonSharedProject?.map((project) => (
                <div
                  key={`others-${project.itemId}`}
                  className="pointer-events-none grayscale"
                  inert
                >
                  <EnvironmentCard
                    key={`others-${project.itemId}`}
                    project={project}
                    isMigrationOngoing={
                      getMigrationStateForTarget(migrationStatus, project.tenantId) ===
                      "in-progress"
                    }
                    isMigrationFailed={
                      getMigrationStateForTarget(migrationStatus, project.tenantId) === "failed"
                    }
                    className="bg-muted"
                  />
                </div>
              ))}
            </div>
          </>
        )}
      </div>
      <Dialog open={addEnvModalOpen} onOpenChange={setAddEnvModalOpen}>
        <DialogContent className="max-h-[90vh] w-[calc(100%-2rem)] overflow-y-auto rounded-lg border p-6 shadow-lg md:max-h-[85vh] md:w-[500px]">
          <DialogHeader className="mb-4">
            <DialogTitle className="text-lg md:text-xl">
              {t("ENVIRONMENTS.ADD_ENVIRONMENT")}
            </DialogTitle>
            <DialogDescription className="flex flex-col gap-2 text-sm md:flex-row md:items-start md:gap-2">
              <span className="flex flex-row items-start gap-2">
                <span>{t("ENVIRONMENTS.ADD_ENVIRONMENTS_HINT")}</span>
                <TooltipProvider>
                  <Tooltip>
                    <TooltipTrigger type="button" asChild>
                      <CircleHelp className="mt-0.5 h-4 w-4 shrink-0" />
                    </TooltipTrigger>
                    <TooltipContent className="max-w-xs text-xs font-normal md:max-w-96 md:text-sm">
                      {t("ENVIRONMENTS.BRANCH_REQUIRED")}
                    </TooltipContent>
                  </Tooltip>
                </TooltipProvider>
              </span>
            </DialogDescription>
          </DialogHeader>
          <div className="max-h-[calc(90vh-160px)] overflow-y-auto md:max-h-[calc(85vh-160px)]">
            <AddEnvironmentModal
              tenantGroupId={groupId ?? undefined}
              projectName={environmentList && environmentList[0]?.projects[0]?.name}
              preSelectedEnvironments={environmentList
                .map((env) => env.projects.map((p) => p.environment))
                .flat()}
              onClose={handleAddEnvModalClose}
            />
          </div>
        </DialogContent>
      </Dialog>
    </main>
  );
};

export const EnvironmentMigrationPage = () => {
  // The wizard lives at /app/data-migration, outside the project routes, so the gated
  // "Start Migration" button is not the only way in — a bookmark or a typed URL reaches it
  // directly. The server refuses at Migrate and Verify either way; this stops someone
  // filling in the whole wizard first only to be turned away at the end.
  const groupId = useProjectStore().selectedTenantGroup;
  const { isLoading, can } = useProjectPermissions(groupId ?? undefined);

  if (isLoading) return <ProjectGroupLoading />;
  if (!can("environments", "migrate")) return <Navigate to="/app/console" replace />;

  return <EnvironmentMigrationWizard />;
};
