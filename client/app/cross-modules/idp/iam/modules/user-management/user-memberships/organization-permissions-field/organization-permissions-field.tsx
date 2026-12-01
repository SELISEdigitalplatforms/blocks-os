import { useState } from "react";
import { Label } from "@/components/ui-kits/label/label";
import { Pagination } from "@/components/ui-kits/pagination/pagination";
import { useT } from "@seliseblocks/genesis-os";
import { IPermission } from "@blocks-idp/iam/models/permission";
import { KeyRound } from "lucide-react";
import { AddOrganizationPermission } from "./add-organization-permission";
import { OrganizationPermissionsList } from "./organization-permissions-list";
import { permissionMatches } from "./permission-selection.utils";

type OrganizationPermissionsFieldProps = {
  permissions: IPermission[];
  onChange: (data: IPermission[]) => void;
  onSave?: () => void;
  description?: string;
  organizationId?: string;
};

export const OrganizationPermissionsField = ({
  permissions,
  onChange,
  onSave,
  description,
  organizationId,
}: OrganizationPermissionsFieldProps) => {
  const { t } = useT("os.idp.users");
  const [filter, setFilter] = useState({ page: 0, pageSize: 5 });

  const onPageChangeHandler = (page: number) => {
    setFilter((filter) => ({ ...filter, page }));
  };

  const slicedPermissions =
    permissions.slice(
      filter.page * filter.pageSize,
      filter.page * filter.pageSize + filter.pageSize,
    ) || [];

  const onAddHandler = (finalSelection: IPermission[]) => {
    onChange(finalSelection);
  };

  const onRemoveHandler = (permission: IPermission) => {
    onChange(permissions.filter((item) => !permissionMatches(item, permission)));
  };

  return (
    <div className="space-y-3">
      <div className="flex flex-row items-center justify-between gap-3">
        {/* The dashboard section heading (Domains, Repositories): small uppercase title, count
            chip, and the description inline beside it. */}
        <div className="flex min-h-9 min-w-0 flex-1 flex-wrap items-center gap-x-2.5 gap-y-1">
          <div className="flex items-center gap-2">
            <Label className="text-[13px] font-bold uppercase tracking-[0.06em] text-high-emphasis">
              {t("ORGANIZATION_PERMISSIONS_FIELD.PERMISSIONS")}
            </Label>
            {permissions.length > 0 && (
              <span className="rounded-[4px] bg-surface-warm px-1 text-[10px] font-semibold leading-4 tabular-nums text-high-emphasis">
                {permissions.length}
              </span>
            )}
          </div>
          <p className="text-[13px] text-muted-foreground">
            {description ?? t("ORGANIZATION_PERMISSIONS_FIELD.DEFAULT_DESCRIPTION")}
          </p>
        </div>
        <div className="shrink-0">
          <AddOrganizationPermission
            onAdd={onAddHandler}
            permissions={permissions}
            onSave={onSave}
            organizationId={organizationId}
          />
        </div>
      </div>
      {permissions.length === 0 ? (
        <div className="flex flex-col items-center justify-center rounded-lg border border-dashed bg-muted/20 py-8 text-center">
          <div className="mx-auto flex h-10 w-10 items-center justify-center rounded-full bg-primary/10">
            <KeyRound className="h-5 w-5 text-primary" />
          </div>
          <p className="mt-3 text-sm font-medium text-foreground">
            {t("ORGANIZATION_PERMISSIONS_FIELD.NO_PERMISSIONS_ADDED")}
          </p>
          <p className="mt-1 text-xs text-muted-foreground">
            {t("ORGANIZATION_PERMISSIONS_FIELD.OPTIONAL_HINT")}
          </p>
        </div>
      ) : (
        <div className="space-y-3">
          <div className="overflow-hidden rounded-lg border">
            <OrganizationPermissionsList
              permissions={slicedPermissions}
              onDelete={(permission) => {
                onRemoveHandler(permission);
              }}
              onSave={onSave}
            />
          </div>
          {permissions.length > filter.pageSize && (
            <div className="flex items-center justify-between border-t pt-3">
              <p className="text-xs text-muted-foreground">
                {t("ORGANIZATION_PERMISSIONS_FIELD.SHOWING", {
                  from: filter.page * filter.pageSize + 1,
                  to: Math.min((filter.page + 1) * filter.pageSize, permissions.length),
                  count: permissions.length,
                })}
              </p>
              <Pagination
                page={filter.page}
                onChange={onPageChangeHandler}
                totalCount={permissions.length || 0}
                pageSize={filter.pageSize}
              />
            </div>
          )}
        </div>
      )}
    </div>
  );
};
