"use client";

import { useProjectStore, useT, tStatic } from "@seliseblocks/genesis-os";
import { PeopleDetailsTab } from "./people-details-tab";
import { PeopleEnvironmentsTab } from "./people-environments-tab";
import { PeopleAccessTab } from "./people-access-tab";
import { useNavigate, useParams } from "react-router";
import { PeopleStatusBadge } from "@/components/people/status-badge";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Button } from "@/components/ui-kits/button/button";
import { ArrowLeft } from "lucide-react";
import { useGetPeople } from "@/hooks/use-people";
import { useGetProjects } from "@/hooks/use-project";
import { useProjectPermissions } from "@/hooks/use-project-access";
import { PeopleGroupedByEnvironments } from "@/models/people";
import { getUserDisplayName } from "@blocks-idp/iam/utils/user-display-name";
import { environmentOptions } from "@/constants/environment-options";
import { useCallback, useMemo, useState } from "react";
// Devices tab temporarily disabled.
// import { UserDevices } from "@blocks-idp/iam/modules/user-management/user-devices"
// import { getRuntimeEnv } from "@/lib/runtime-env"

// The route id is the People row's own userId (the People table links with it), so the row is
// matched on that id alone. Nothing else may stand in for it: a fallback could label this page
// with somebody else's name and environments.
export const findPersonRow = (
  people: PeopleGroupedByEnvironments[] | undefined,
  userId: string,
) => {
  const normalizedId = userId.toLowerCase();
  return (people ?? []).find(
    (candidate) =>
      !!normalizedId && candidate.peopleDetails?.userId?.toLowerCase() === normalizedId,
  );
};

export const PersonDetailPage = () => {
  const { t } = useT("os.people");
  const { id = "" } = useParams<{
    id: string;
    tenantGroupId: string;
  }>();
  const navigate = useNavigate();
  const { selectedTenantGroup } = useProjectStore();

  // Owner-only: only an owner may read or write another member's grants, so the access card is
  // rendered for them alone.
  // An owner's own grants are the whole catalog, so this doubles as the list of everything
  // grantable — no separate per-person endpoint to fetch it from.
  const {
    isOwner,
    can,
    menus: catalogMenus,
  } = useProjectPermissions(selectedTenantGroup ?? undefined);

  // The person comes from People/Gets, filtered to this member's rows in the group. This page
  // runs at project level with a plain root token, so it must not ask IAM for the user: the root
  // tenant guard refuses `GET iam/users/{id}` there (under a root token that endpoint reads every
  // Blocks Cloud account). People/Gets is a project-scoped console endpoint and already carries
  // the profile fields this page shows. An id outside the group returns no row.
  const { data: peopleResponse, isLoading: isPeopleLoading } = useGetPeople({
    page: 0,
    pageSize: 100,
    filter: "",
    searchField: "email",
    userId: id,
    enabled: !!id,
  });
  const peopleRows = peopleResponse?.peoples;
  const person = findPersonRow(peopleRows, id);
  const member = person?.peopleDetails;
  const fullName = member ? getUserDisplayName(member) : "";

  const { data: environmentList, isLoading: isProjectLoading } = useGetProjects({
    tenantGroupId: selectedTenantGroup ?? "",
    enabled: !!selectedTenantGroup,
  });

  const sharedEnvironments = person?.sharedEnviroments || [];

  // Read the rows as well as the derived field. `role` is newer than the rows, so relying on
  // it alone shows an owner the grant form on any server that predates it — and an owner has
  // nothing to grant.
  const isTargetOwner =
    person?.role?.toLowerCase() === "owner" || sharedEnvironments.some((env) => env.isCreator);
  const projectRole = isTargetOwner ? "Owner" : "Contributor";
  const isPending =
    sharedEnvironments.some((env) => !env.isInvitationConfirmed) &&
    !sharedEnvironments.some((env) => env.isCreator);

  // Same rule as the People table: not activated yet (no password or unverified) or deactivated.
  const isInactive = !!member && (member.allowResendActivation || member.isActive === false);

  const isLoading = isPeopleLoading || (!!member && isProjectLoading);

  // Every environment of the project, in the usual order, for the access card's columns.
  const projectEnvironments = useMemo(() => {
    const group = environmentList?.[0];
    const all = [...(group?.projects ?? []), ...(group?.nonSharedProject ?? [])];
    const unique = all.filter(
      (project, index) => all.findIndex((other) => other.tenantId === project.tenantId) === index,
    );
    const rank = (environment: string) => {
      const index = environmentOptions.findIndex((option) => option.value === environment);
      return index === -1 ? environmentOptions.length : index;
    };
    return unique
      .map((project) => ({ tenantId: project.tenantId, environment: project.environment }))
      .sort((a, b) => rank(a.environment) - rank(b.environment));
  }, [environmentList]);

  // On a narrow card, the second step (one menu) takes the page: the header, details and
  // Environment Access are hidden until the owner goes back to the menu list (SPEC37 §4 Phone).
  const [accessDetailStep, setAccessDetailStep] = useState(false);
  const onDetailStepChange = useCallback((detail: boolean) => setAccessDetailStep(detail), []);
  const personName = member?.firstName?.trim() || member?.email || "";
  // Devices tab temporarily disabled.
  // const projectKey = getRuntimeEnv("BLOCKS_X_BLOCKS_KEY") || ""

  return (
    <main className="flex min-w-0 flex-1 flex-col gap-6 p-4 sm:p-6">
      <div hidden={accessDetailStep}>
        <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
          <Button
            variant="ghost"
            size="icon"
            onClick={() => navigate(-1)}
            aria-label={t("PERSON_DETAIL_PAGE.BACK_TO_PEOPLE")}
          >
            <ArrowLeft className="h-5 w-5" />
          </Button>
          {isLoading ? (
            <Skeleton className="h-8 w-48" />
          ) : (
            <>
              <h1 className="min-w-0 text-2xl font-bold tracking-tight">
                {fullName || t("PERSON_DETAIL_PAGE.PERSON_S_DETAILS")}
              </h1>
              {isPending && (
                <PeopleStatusBadge
                  status={tStatic("os.people", "PERSON_DETAIL_PAGE.PENDING_INVITE")}
                  className="w-fit bg-warning-100 px-2 py-0.5 text-xs font-normal text-warning-700"
                />
              )}
              {isInactive && (
                <PeopleStatusBadge
                  status={t("PERSON_DETAIL_PAGE.INACTIVE")}
                  className="w-fit bg-blocks-error-100 px-2 py-0.5 text-xs font-normal text-blocks-error-800"
                />
              )}
            </>
          )}
        </div>
      </div>

      {/* One page rather than tabs. Details, Environments and Access held six fields, a
          handful of chips and a checkbox list between them — never enough to justify hiding
          two-thirds of the page behind a tab strip. */}
      <div className="flex flex-col gap-6">
        {!accessDetailStep && <PeopleDetailsTab member={member} projectRole={projectRole} />}

        {!accessDetailStep && (
          <PeopleEnvironmentsTab
            member={member}
            person={person}
            peopleData={peopleRows}
            environmentList={environmentList}
            canRemove={can("people", "remove")}
            canInvite={can("people", "invite")}
          />
        )}

        {isOwner && !isTargetOwner && selectedTenantGroup && id && (
          <PeopleAccessTab
            projectGroupId={selectedTenantGroup}
            userId={id}
            isViewerOwner={isOwner}
            catalogMenus={catalogMenus}
            accessPolicies={person?.accessPolicies ?? []}
            sharedEnvironments={sharedEnvironments}
            environments={projectEnvironments}
            personName={personName}
            isPending={isPending}
            isTargetOwner={isTargetOwner}
            isLoading={isPeopleLoading || isProjectLoading}
            onDetailStepChange={onDetailStepChange}
          />
        )}
      </div>
    </main>
  );
};
