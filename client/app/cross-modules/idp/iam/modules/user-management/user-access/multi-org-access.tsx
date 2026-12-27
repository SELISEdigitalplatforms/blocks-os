import { useEffect, useMemo, useRef, useState } from "react";
import { useQueryState } from "nuqs";
import { IRole } from "@blocks-idp/iam/models/role";
import { IPermission } from "@blocks-idp/iam/models/permission";
import { useGetRoles } from "@blocks-idp/iam/hooks/use-roles";
import { useGetPermissions } from "@blocks-idp/iam/hooks/use-permission";
import { useGetOrganizations } from "@blocks-idp/iam/hooks/use-organization";
import { useGetUserById, useUpdateUserAccessControl } from "@blocks-idp/iam/hooks/use-user";
import { createRoleStub } from "@blocks-idp/iam/utils/role-stub";
import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Button } from "@/components/ui-kits/button/button";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/components/ui-kits/tooltip/tooltip";
import { Building2, UserMinus } from "lucide-react";
import { ManageOrganizationDialog } from "../user-memberships/manage-organization-dialog";
import { RemoveMembership } from "../user-memberships/remove-membership";
import { RolesPermissionsPillEditor } from "./roles-permissions-pill-editor";
import { UserOrganizationRow } from "./user-organizations-list";
import { IMembership } from "@blocks-idp/iam/models/user";
import { useT } from "@seliseblocks/genesis-os";
import { useCan } from "@/lib/feature-access/feature-access-context";

type MultiOrgAccessProps = {
  userId: string;
  projectKey: string;
};

const encodeOrgSelection = (userId: string, orgId: string) => `${userId}:${orgId}`;
const decodeOrgSelection = (value: string): { userId: string; orgId: string } | null => {
  const idx = value.indexOf(":");
  if (idx <= 0 || idx === value.length - 1) return null;
  return { userId: value.slice(0, idx), orgId: value.slice(idx + 1) };
};

export const MultiOrgAccess = ({ userId, projectKey }: MultiOrgAccessProps) => {
  const { t } = useT("os.idp.users");
  // Removing a person from an organization needs `users::revoke` (SPEC37 H13).
  const canRevoke = useCan()("users", "revoke");
  // Persist the per-user organization selection in the URL so it survives
  // tab switches, navigation back/forth, and reloads, but resets when the
  // user id changes (encoded value mismatch).
  const [persistedSelection, setPersistedSelection] = useQueryState("userOrgSelection", {
    defaultValue: "",
  });
  const decoded = decodeOrgSelection(persistedSelection);
  const isScopedToCurrentUser = !!decoded && decoded.userId === userId;
  const selectedOrgId = isScopedToCurrentUser ? decoded!.orgId : "";
  const setSelectedOrgId = (orgId: string) => {
    setPersistedSelection(orgId ? encodeOrgSelection(userId, orgId) : null);
  };

  // Clear the URL selection if it was scoped to a different user (e.g. user
  // navigated to a different user-detail page with the param still in the URL).
  const hasClearedStaleSelectionRef = useRef(false);
  useEffect(() => {
    if (persistedSelection && !isScopedToCurrentUser && !hasClearedStaleSelectionRef.current) {
      hasClearedStaleSelectionRef.current = true;
      setPersistedSelection(null);
    }
    // Reset the latch when the persisted value actually changes (e.g. user
    // picked something) so future mismatches still get cleared.
    if (!persistedSelection) {
      hasClearedStaleSelectionRef.current = false;
    }
  }, [persistedSelection, isScopedToCurrentUser, setPersistedSelection]);
  const [selectedRoles, setSelectedRoles] = useState<IRole[]>([]);
  const [selectedPermissions, setSelectedPermissions] = useState<IPermission[]>([]);
  const [isManageOpen, setIsManageOpen] = useState(false);
  const [revokeTarget, setRevokeTarget] = useState<UserOrganizationRow | null>(null);

  const { data: userData, isLoading: isUserLoading } = useGetUserById({ id: userId, projectKey });
  const { data: orgsData, isLoading: isOrgsLoading } = useGetOrganizations({
    projectKey,
    page: 0,
    pageSize: 1000,
  });

  const orgById = useMemo(
    () => new Map((orgsData?.organizations || []).map((org) => [org.itemId, org])),
    [orgsData?.organizations],
  );

  const getExistingSelection = (orgId: string) => {
    const user = userData?.data;
    if (!user || !orgId) return { roleSlugs: [], permissionResources: [] };
    const membership = user.organizations?.find((item) => item.organizationId === orgId);
    if (membership) {
      return {
        roleSlugs: membership.roles ?? [],
        permissionResources: membership.permissions ?? [],
      };
    }
    return {
      roleSlugs: user.OrganizationsRoles?.[orgId] ?? user.roles?.[orgId] ?? [],
      permissionResources:
        user.OrganizationsPermissions?.[orgId] ?? user.permissions?.[orgId] ?? [],
    };
  };

  const organizationRows: UserOrganizationRow[] = useMemo(() => {
    const user = userData?.data;
    if (!user) return [];
    const orgIds =
      user.organizationIds?.length > 0
        ? user.organizationIds
        : ((user as { OrganizationIds?: string[] }).OrganizationIds ?? []);
    return orgIds.map((orgId) => {
      const { roleSlugs, permissionResources } = getExistingSelection(orgId);
      const org = orgById.get(orgId);
      return {
        organizationId: orgId,
        name: org?.name || orgId,
        isEnabled: org ? !org.isDisabled : true,
        roleCount: roleSlugs.length,
        permissionCount: permissionResources.length,
      };
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [userData?.data, orgById]);

  // Always send the selected organization's `itemId` as the `organizationId`
  // on roles/permissions queries and updates, never the tenant id. Fall back
  // to the first available org, and disable the queries if no org exists yet.
  const organizationIdForQueries = selectedOrgId || organizationRows[0]?.organizationId || "";

  const { data: rolesData } = useGetRoles({
    page: 0,
    pageSize: 1000,
    sort: { property: "Name", isDescending: false },
    filter: { search: "" },
    projectKey: organizationIdForQueries,
    organizationId: organizationIdForQueries,
  });
  const { data: permissionsData } = useGetPermissions({
    projectKey: organizationIdForQueries,
    organizationId: organizationIdForQueries,
    page: 0,
    pageSize: 1000,
    search: "",
    isBuiltIn: "",
    roles: [],
  });
  const { mutateAsync } = useUpdateUserAccessControl({
    id: userId,
    projectKey: organizationIdForQueries,
  });

  const roleBySlug = useMemo(
    () => new Map((rolesData?.data || []).map((role) => [role.slug, role])),
    [rolesData?.data],
  );
  const permissionByResource = useMemo(
    () =>
      new Map((permissionsData?.data || []).map((permission) => [permission.resource, permission])),
    [permissionsData?.data],
  );

  const applyOrgSelection = (orgId: string) => {
    const { roleSlugs, permissionResources } = getExistingSelection(orgId);
    setSelectedRoles(roleSlugs.map((slug) => roleBySlug.get(slug) ?? createRoleStub({ slug })));
    setSelectedPermissions(
      permissionResources.map(
        (resource) =>
          permissionByResource.get(resource) ??
          ({ itemId: resource, name: resource, resource, resourceGroup: "Other" } as IPermission),
      ),
    );
  };

  const selectOrg = (orgId: string) => {
    setSelectedOrgId(orgId);
    applyOrgSelection(orgId);
  };

  const hydratedKeyRef = useRef("");
  useEffect(() => {
    const orgId = selectedOrgId || organizationRows[0]?.organizationId;
    if (!orgId || !userData?.data) return;

    const hydrationKey = `${userData.data.itemId}:${orgId}:${rolesData?.data?.length ?? 0}:${permissionsData?.data?.length ?? 0}`;
    const shouldHydrate = hydrationKey !== hydratedKeyRef.current;

    if (!shouldHydrate) return;

    hydratedKeyRef.current = hydrationKey;
    if (!selectedOrgId) setSelectedOrgId(orgId);
    applyOrgSelection(orgId);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [
    selectedOrgId,
    organizationRows,
    userData?.data,
    rolesData?.data,
    permissionsData?.data,
    roleBySlug,
    permissionByResource,
  ]);

  // Refs so the deferred `onSave` callback always reads the latest selection.
  // `setSelectedRoles`/`setSelectedPermissions` from the add modal are queued
  // and the closure passed to `onSave` would otherwise capture stale state.
  const selectedRolesRef = useRef<IRole[]>(selectedRoles);
  const selectedPermissionsRef = useRef<IPermission[]>(selectedPermissions);
  useEffect(() => {
    selectedRolesRef.current = selectedRoles;
  }, [selectedRoles]);
  useEffect(() => {
    selectedPermissionsRef.current = selectedPermissions;
  }, [selectedPermissions]);

  const onSave = async () => {
    try {
      const res = await mutateAsync({
        roles: selectedRolesRef.current.map((role) => role.slug),
        permissions: selectedPermissionsRef.current.map((permission) => permission.resource),
        organizationId: selectedOrgId,
      });
      if (!res.isSuccess) {
        const errorMsg =
          res.errors && typeof res.errors === "object"
            ? (Object.values(res.errors as Record<string, string>)[0] ??
              t("MULTI_ORG_ACCESS.FAILED_TO_SAVE"))
            : (res.errors as string) || t("MULTI_ORG_ACCESS.FAILED_TO_SAVE");
        showErrorToast({ errors: errorMsg });
        return;
      }
      showSuccessToast({ description: t("MULTI_ORG_ACCESS.UPDATED") });
    } catch (error) {
      showErrorToast({
        errors:
          typeof error === "object" && error !== null && "errors" in error
            ? (error as { errors: unknown }).errors
            : t("MULTI_ORG_ACCESS.SOMETHING_WENT_WRONG"),
      });
    }
  };

  const selectedOrgRow = organizationRows.find((org) => org.organizationId === selectedOrgId);
  const isLoading = isUserLoading || isOrgsLoading;

  return (
    <div className="flex h-full min-h-0 min-w-0 flex-col overflow-hidden rounded-lg border bg-card p-6">
      {isLoading && (
        <div className="space-y-4">
          <Skeleton className="h-6 w-40" />
          <Skeleton className="h-9 w-full" />
        </div>
      )}
      {!isLoading &&
        (organizationRows.length === 0 ? (
          <div className="flex min-h-0 flex-1 flex-col items-center justify-center gap-2 py-16 text-center text-sm text-muted-foreground">
            <Building2 className="h-6 w-6" />
            {t("MULTI_ORG_ACCESS.NO_ORGANIZATIONS_ASSIGNED")}
          </div>
        ) : (
          <>
            <div className="flex shrink-0 items-center justify-between gap-3">
              <div className="flex min-w-0 flex-1 flex-col gap-2">
                <label
                  htmlFor="access-org-select"
                  className="mb-2 text-base font-semibold text-high-emphasis"
                >
                  {t("MULTI_ORG_ACCESS.ORGANIZATION")}
                </label>
                <Select value={selectedOrgId} onValueChange={selectOrg}>
                  <SelectTrigger
                    id="access-org-select"
                    className="h-auto w-full max-w-[320px] gap-2 border-input bg-background text-md font-semibold text-high-emphasis text-left"
                  >
                    <SelectValue
                      placeholder={t("MULTI_ORG_ACCESS.SELECT_ORGANIZATION_PLACEHOLDER")}
                    />
                  </SelectTrigger>
                  <SelectContent>
                    {organizationRows.map((org) => (
                      <SelectItem key={org.organizationId} value={org.organizationId}>
                        <div className="flex flex-col ">
                          <span className="font-semibold">{org.name}</span>
                          <span className="text-xs font-normal text-muted-foreground">
                            {t("MULTI_ORG_ACCESS.SUMMARY", {
                              roles: t("MULTI_ORG_ACCESS.ROLE_COUNT", { count: org.roleCount }),
                              permissions: t("MULTI_ORG_ACCESS.PERMISSION_COUNT", {
                                count: org.permissionCount,
                              }),
                            })}
                          </span>
                        </div>
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </div>
              {selectedOrgRow && canRevoke && (
                <TooltipProvider>
                  <Tooltip>
                    <TooltipTrigger asChild>
                      <span className="mt-6 inline-flex shrink-0">
                        <Button
                          variant="ghost"
                          size="icon"
                          className="h-8 w-8 bg-destructive/10 text-destructive hover:bg-destructive hover:text-destructive-foreground disabled:pointer-events-none disabled:opacity-50"
                          onClick={() => setRevokeTarget(selectedOrgRow)}
                          aria-label={t("MULTI_ORG_ACCESS.REVOKE_ARIA_LABEL", {
                            name: selectedOrgRow.name,
                          })}
                        >
                          <UserMinus className="h-4 w-4" />
                        </Button>
                      </span>
                    </TooltipTrigger>
                    <TooltipContent side="left">
                      {t("MULTI_ORG_ACCESS.REVOKE_USER_ACCESS")}
                    </TooltipContent>
                  </Tooltip>
                </TooltipProvider>
              )}
            </div>
            <div className="scrollbar-slim flex min-h-0 flex-1 flex-col overflow-y-auto pt-4 pr-1">
              {selectedOrgRow ? (
                <RolesPermissionsPillEditor
                  roles={selectedRoles}
                  permissions={selectedPermissions}
                  onRolesChange={setSelectedRoles}
                  onPermissionsChange={setSelectedPermissions}
                  rolesDescription={t("MULTI_ORG_ACCESS.ROLES_DESCRIPTION")}
                  permissionsDescription={t("MULTI_ORG_ACCESS.PERMISSIONS_DESCRIPTION")}
                  onSave={onSave}
                  organizationId={organizationIdForQueries}
                />
              ) : (
                <div className="flex min-h-0 flex-1 flex-col items-center justify-center gap-2 py-16 text-center text-sm text-muted-foreground">
                  <Building2 className="h-6 w-6" />
                  {t("MULTI_ORG_ACCESS.SELECT_ORGANIZATION_HINT")}
                </div>
              )}
            </div>
          </>
        ))}

      {revokeTarget && (
        <RemoveMembership
          open={!!revokeTarget}
          onOpenChange={(open) => !open && setRevokeTarget(null)}
          membership={
            {
              organizationId: revokeTarget.organizationId,
              roles: [],
              permissions: [],
            } as IMembership
          }
          organizationName={revokeTarget.name}
          userId={userId}
          projectKey={projectKey}
          onSuccess={() => {
            const remaining = organizationRows.filter(
              (row) => row.organizationId !== revokeTarget.organizationId,
            );
            if (selectedOrgId === revokeTarget.organizationId) {
              const next = remaining[0]?.organizationId ?? "";
              if (next) selectOrg(next);
              else setSelectedOrgId("");
            }
            setRevokeTarget(null);
          }}
        />
      )}

      <ManageOrganizationDialog
        open={isManageOpen}
        onOpenChange={setIsManageOpen}
        userId={userId}
        organizations={orgsData?.organizations ?? []}
        isOrgsLoading={isOrgsLoading}
      />
    </div>
  );
};
