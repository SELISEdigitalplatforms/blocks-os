import { useT } from "@seliseblocks/genesis-os";
import { FilterControls, SortValue } from "@/components/filter-toolbar";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { ArchiveAction } from "@blocks-idp/iam/components/archive-action";
import { DisabledReason } from "@blocks-idp/iam/components/disabled-reason";
import { useDeleteRole } from "@blocks-idp/iam/hooks/use-roles";
import { useGrantScope } from "@blocks-idp/iam/hooks/use-grant-scope";
import { IRole } from "@blocks-idp/iam/models/role";
import { useScopedPath } from "@seliseblocks/genesis-os/hooks";
import { Pencil, ShieldCheck } from "lucide-react";
import { useCallback, useState } from "react";
import { useNavigate } from "react-router";
import { UpdateRole } from "../update-role/update-role";
import { useRolesSortQueryParams } from "./roles-filter-toolbar";

type RolesTableProps = {
  roles: IRole[];
  isLoading: boolean;
  showDefaultOriginBadge?: boolean;
};

const BASE_GRID = "md:grid-cols-[minmax(200px,1fr)_140px_120px_minmax(200px,1fr)_88px]";
const MANAGED_BY_GRID =
  "md:grid-cols-[minmax(200px,1fr)_140px_120px_minmax(140px,0.8fr)_minmax(200px,1fr)_88px]";

const LoadingSkelton = () => (
  <div className="flex flex-col divide-y divide-border/50">
    {Array.from({ length: 6 }).map((_, index) => (
      <div key={index} className="flex min-h-[60px] items-center gap-3 py-3">
        <Skeleton className="h-8 w-8 shrink-0 rounded-full" />
        <Skeleton className="h-6 w-full rounded-sm" />
      </div>
    ))}
  </div>
);

const RoleRowActions = ({ row, onEdit }: { row: IRole; onEdit: (role: IRole) => void }) => {
  const { t } = useT("os.idp.roles");
  const { mutateAsync, isPending } = useDeleteRole();
  const { roleEditBlock } = useGrantScope();
  const blockedReason = roleEditBlock(row);
  return (
    <div
      className="flex justify-end"
      role="presentation"
      onClick={(event) => event.stopPropagation()}
      onKeyDown={(event) => event.stopPropagation()}
    >
      {blockedReason ? (
        <DisabledReason reason={blockedReason}>
          <Button
            size="icon"
            className="h-8 w-8 rounded-sm"
            variant="ghost"
            aria-label={t("ROLES_LIST.EDIT_ROLE", { name: row.name })}
            disabled
          >
            <Pencil className="h-4 w-4" />
          </Button>
        </DisabledReason>
      ) : (
        <Button
          size="icon"
          className="h-8 w-8 rounded-sm"
          variant="ghost"
          aria-label={t("ROLES_LIST.EDIT_ROLE", { name: row.name })}
          onClick={() => onEdit(row)}
        >
          <Pencil className="h-4 w-4" />
        </Button>
      )}
      {!row.createdFromDefault && !blockedReason && (
        <ArchiveAction
          entity="role"
          name={row.name}
          itemId={row.itemId}
          archive={mutateAsync}
          isPending={isPending}
        />
      )}
    </div>
  );
};

export const RolesList = ({
  roles,
  isLoading,
  showDefaultOriginBadge = false,
}: RolesTableProps) => {
  const { t } = useT("os.idp.roles");
  const { sortQueryParams, setSortQueryParams } = useRolesSortQueryParams();
  const [selectedRole, setSelectedRole] = useState<IRole | null>(null);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const sortHandler = useCallback(
    (value: SortValue) => setSortQueryParams(value),
    [setSortQueryParams],
  );
  const { scope } = useGrantScope();
  // Shown once the grant scope has loaded (system user too), or when a role already has a parent.
  const showManagedBy = Boolean(scope) || roles.some((role) => Boolean(role.parentRoleSlug));
  const gridColumns = showManagedBy ? MANAGED_BY_GRID : BASE_GRID;
  const nameBySlug = new Map(roles.map((role) => [role.slug, role.name]));
  const openRole = (itemId: string) => navigate(scoped(`iam/role-detail/${itemId}`));

  if (isLoading) return <LoadingSkelton />;
  if (!roles.length) {
    return (
      <div className="flex min-h-[420px] flex-col items-center justify-center gap-3 py-16 text-center text-sm text-muted-foreground">
        <ShieldCheck className="h-6 w-6" />
        {t("ROLES_LIST.EMPTY")}
      </div>
    );
  }

  return (
    <>
      <div className="overflow-x-hidden md:overflow-x-auto">
        <div className="flex flex-col md:min-w-[840px]">
          <div
            data-grid-header=""
            className={`hidden min-h-10 items-center gap-4 border-b border-border px-0 text-[11px] font-semibold uppercase tracking-[0.08em] text-primary md:grid ${gridColumns}`}
          >
            <FilterControls.SortHeader
              id="Name"
              label={t("common:NAME")}
              value={sortQueryParams}
              onChange={sortHandler}
            />
            <FilterControls.SortHeader
              id="Slug"
              label={t("ROLES_LIST.COLUMN_SLUG")}
              value={sortQueryParams}
              onChange={sortHandler}
            />
            <FilterControls.SortHeader
              id="Count"
              label={t("ROLES_LIST.COLUMN_PERMISSIONS")}
              value={sortQueryParams}
              onChange={sortHandler}
            />
            {showManagedBy && <span>{t("ROLES_LIST.COLUMN_MANAGED_BY")}</span>}
            <span>{t("common:DESCRIPTION")}</span>
            <span />
          </div>

          {roles.map((role) => (
            <div // NOSONAR: row opens the role by click/Enter/Space; it holds action buttons, so it can't be a <button>
              key={role.itemId}
              role="button"
              aria-label={t("ROLES_LIST.OPEN_ROLE", { name: role.name })}
              tabIndex={0}
              onClick={() => openRole(role.itemId)}
              onKeyDown={(event) => {
                if (event.key === "Enter" || event.key === " ") {
                  event.preventDefault();
                  openRole(role.itemId);
                }
              }}
              className={`group flex cursor-pointer flex-col gap-3 border-b border-border/50 px-0 py-3 outline-none transition-colors last:border-b-0 hover:bg-primary/5 focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring md:grid md:min-h-[60px] md:items-center md:gap-4 md:py-2 ${gridColumns}`}
            >
              <div className="flex min-w-0 items-center gap-3">
                <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-full bg-primary/10 text-primary">
                  <ShieldCheck className="h-4 w-4" />
                </div>
                <div className="flex min-w-0 items-center gap-1.5">
                  <p
                    className="truncate text-[13px] font-medium text-high-emphasis"
                    title={role.name}
                  >
                    {role.name}
                  </p>
                  {showDefaultOriginBadge && role.createdFromDefault && (
                    <Badge variant="secondary" className="shrink-0 font-normal">
                      {t("ROLES_LIST.BADGE_DEFAULT")}
                    </Badge>
                  )}
                </div>
              </div>
              <div className="min-w-0">
                <span className="text-xs text-muted-foreground md:hidden">
                  {t("ROLES_LIST.COLUMN_SLUG")}
                </span>
                <Badge variant="secondary" className="w-fit max-w-full font-normal">
                  <span className="truncate" title={role.slug}>
                    {role.slug}
                  </span>
                </Badge>
              </div>
              <div className="flex items-center justify-between gap-3 md:block">
                <span className="text-xs text-muted-foreground md:hidden">
                  {t("ROLES_LIST.COLUMN_PERMISSIONS")}
                </span>
                <Badge variant="secondary" className="w-fit">
                  {t("ROLES_LIST.PERMISSION_COUNT", { count: role.count })}
                </Badge>
              </div>
              {showManagedBy && (
                <div className="min-w-0">
                  <span className="text-xs text-muted-foreground md:hidden">
                    {t("ROLES_LIST.COLUMN_MANAGED_BY")}
                  </span>
                  <p
                    className="truncate text-sm text-muted-foreground"
                    data-testid="managed-by-cell"
                  >
                    {role.parentRoleSlug
                      ? (nameBySlug.get(role.parentRoleSlug) ?? role.parentRoleSlug)
                      : "-"}
                  </p>
                </div>
              )}
              <div className="min-w-0">
                <span className="text-xs text-muted-foreground md:hidden">
                  {t("common:DESCRIPTION")}
                </span>
                <p className="truncate text-sm text-muted-foreground" title={role.description}>
                  {role.description || "-"}
                </p>
              </div>
              <RoleRowActions row={role} onEdit={setSelectedRole} />
            </div>
          ))}
        </div>
      </div>
      {selectedRole && (
        <Dialog
          open
          onOpenChange={(value) => {
            if (!value) setSelectedRole(null);
          }}
        >
          <UpdateRole role={selectedRole} isOpen onClose={() => setSelectedRole(null)} />
        </Dialog>
      )}
    </>
  );
};
