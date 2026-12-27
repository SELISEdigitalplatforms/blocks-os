import { FilterControls } from "@/components/filter-toolbar";
import { showErrorToast } from "@/hooks/use-toast";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui-kits/dialog/dialog";
import { Pagination } from "@/components/ui-kits/pagination/pagination";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import { useGetGrantablePermissions } from "@blocks-idp/iam/hooks/use-permission";
import { IPermission, RESOURCE_TYPE } from "@blocks-idp/iam/models/permission";
import { Plus, KeyRound } from "lucide-react";
import { useMemo, useState } from "react";
import {
  MAX_PERMISSIONS_PER_USER,
  getPermissionLimitMessage,
  getNewlySelectedPermissions,
  getTotalPermissionCount,
  isAtMaxPermissions,
  isPermissionInList,
  shouldDisablePermissionCheckbox,
  togglePermissionSelection,
} from "./permission-selection.utils";
import { GrantHint } from "@blocks-idp/iam/components/grant-hint";
import { useCan } from "@/lib/feature-access/feature-access-context";

type AddOrganizationPermissionProps = {
  permissions: IPermission[];
  /**
   * Called with the final selection state on confirm. The argument contains
   * every permission that should remain assigned — pre-existing assignments
   * that the user unchecked are removed, and newly checked ones are added.
   */
  onAdd: (data: IPermission[]) => void;
  onSave?: () => void;
  organizationId?: string;
};

export const AddOrganizationPermission = ({
  onAdd,
  permissions,
  onSave,
  organizationId,
}: AddOrganizationPermissionProps) => {
  const { t } = useT("os.idp.users");
  // Changing a person's roles or permissions needs `users::roles` (SPEC37 H13, Appendix B).
  const canChangeRoles = useCan()("users", "roles");
  const tenantId = useProjectStore().selectedProject?.tenantId || "";
  const scopeKey = organizationId || tenantId;
  const [open, setOpen] = useState<boolean>(false);
  const [selectedPermissions, setSelectedPermissions] = useState<IPermission[]>(permissions);
  const [filter, setFilter] = useState({
    page: 0,
    pageSize: 5,
    isBuiltIn: "",
    roles: [],
    search: "",
  });

  const { data, isLoading } = useGetGrantablePermissions(
    {
      ...filter,
      projectKey: scopeKey,
      // See the matching note in add-organization-role: projectKey is a cache
      // discriminator, organizationId is what scopes the query.
      organizationId,
    },
    { enabled: open && !!scopeKey },
  );

  const reset = () => {
    setSelectedPermissions(permissions);
    setFilter({ page: 0, pageSize: 5, isBuiltIn: "", roles: [], search: "" });
  };

  const newlySelectedPermissions = useMemo(
    () => getNewlySelectedPermissions(selectedPermissions, permissions),
    [selectedPermissions, permissions],
  );

  const deselectedPermissions = useMemo(
    () => permissions.filter((assigned) => !isPermissionInList(assigned, selectedPermissions)),
    [permissions, selectedPermissions],
  );

  const finalSelection = useMemo(
    () => [
      ...permissions.filter((p) => !isPermissionInList(p, deselectedPermissions)),
      ...newlySelectedPermissions,
    ],
    [permissions, newlySelectedPermissions, deselectedPermissions],
  );

  const totalPermissionCount = getTotalPermissionCount(permissions, selectedPermissions);
  const atMaxPermissions = isAtMaxPermissions(permissions, selectedPermissions);

  const onCheckedChangeHandler = (checked: boolean, permission: IPermission) => {
    setSelectedPermissions((currentSelection) => {
      const result = togglePermissionSelection(checked, permission, permissions, currentSelection);

      if (result.blocked) {
        showErrorToast({ errors: getPermissionLimitMessage() });
        return currentSelection;
      }

      return result.selectedPermissions;
    });
  };

  const getCheckboxAriaLabel = (item: IPermission) => {
    const selected = isPermissionInList(item, selectedPermissions);
    const disabled = shouldDisablePermissionCheckbox(item, permissions, selectedPermissions);

    if (disabled && atMaxPermissions) {
      return t("ADD_ORGANIZATION_PERMISSION.UNAVAILABLE_ARIA_LABEL", {
        name: item.name,
        max: MAX_PERMISSIONS_PER_USER,
      });
    }
    return t(
      selected
        ? "ADD_ORGANIZATION_PERMISSION.DESELECT_PERMISSION"
        : "ADD_ORGANIZATION_PERMISSION.SELECT_PERMISSION",
      { name: item.name },
    );
  };

  if (!canChangeRoles) return null;
  return (
    <Dialog
      open={open}
      onOpenChange={(value) => {
        if (!value) reset();
        setOpen(value);
      }}
    >
      <DialogTrigger asChild>
        <Button
          size="sm"
          variant="ghost"
          className="text-primary bg-accent hover:bg-transparent hover:text-accent-foreground"
          type="button"
          onClick={(e) => e.stopPropagation()}
        >
          <Plus className="h-4 w-4 md:mr-1.5" />
          <span className="sr-only sm:not-sr-only">
            {t("ADD_ORGANIZATION_PERMISSION.MANAGE_PERMISSIONS")}
          </span>
        </Button>
      </DialogTrigger>
      <DialogContent className="flex max-h-[560px] flex-col gap-3 overflow-hidden sm:max-w-2xl">
        <DialogHeader>
          <div className="flex items-center gap-2">
            <DialogTitle className="text-left">
              {t("ADD_ORGANIZATION_PERMISSION.TITLE")}
            </DialogTitle>
            <Badge
              variant="success"
              className="font-normal"
              aria-live="polite"
              aria-label={t("ADD_ORGANIZATION_PERMISSION.SELECTED_ARIA_LABEL", {
                count: totalPermissionCount,
                max: MAX_PERMISSIONS_PER_USER,
              })}
            >
              {t("ADD_ORGANIZATION_PERMISSION.SELECTED_BADGE", {
                count: totalPermissionCount,
                max: MAX_PERMISSIONS_PER_USER,
              })}
            </Badge>
          </div>
          <DialogDescription className="text-left">
            {t("ADD_ORGANIZATION_PERMISSION.MAX_PERMISSIONS_DESCRIPTION", {
              max: MAX_PERMISSIONS_PER_USER,
            })}
          </DialogDescription>
        </DialogHeader>
        <GrantHint kind="permissions" />
        <div>
          <FilterControls.SearchInput
            placeholder={t("ADD_ORGANIZATION_PERMISSION.SEARCH_PLACEHOLDER")}
            onChange={(search) => setFilter((prev) => ({ ...prev, search, page: 0 }))}
            value={filter.search}
            className="h-fit w-full py-3"
          />
        </div>
        {isLoading && (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead></TableHead>
                <TableHead>{t("ADD_ORGANIZATION_PERMISSION.COLUMN_NAME")}</TableHead>
                <TableHead>{t("ADD_ORGANIZATION_PERMISSION.COLUMN_TYPE")}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {Array.from({ length: filter.pageSize }).map((_, idx) => (
                <TableRow key={idx}>
                  <TableCell>
                    <Skeleton className="h-4 w-4 rounded bg-gray-200" />
                  </TableCell>
                  <TableCell>
                    <Skeleton className="h-5 w-24 rounded bg-gray-200" />
                  </TableCell>
                  <TableCell>
                    <Skeleton className="h-4 w-16 rounded bg-gray-200" />
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
        {!isLoading &&
          (data && data.data.length > 0 ? (
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead></TableHead>
                  <TableHead>{t("ADD_ORGANIZATION_PERMISSION.COLUMN_NAME")}</TableHead>
                  <TableHead>{t("ADD_ORGANIZATION_PERMISSION.COLUMN_TYPE")}</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {data.data.map((item) => {
                  const checked = isPermissionInList(item, selectedPermissions);
                  const disabled = shouldDisablePermissionCheckbox(
                    item,
                    permissions,
                    selectedPermissions,
                  );

                  return (
                    <TableRow key={item.itemId}>
                      <TableCell>
                        <Checkbox
                          checked={checked}
                          disabled={disabled}
                          aria-label={getCheckboxAriaLabel(item)}
                          onCheckedChange={(value) => onCheckedChangeHandler(!!value, item)}
                        />
                      </TableCell>
                      <TableCell>
                        <Badge variant="secondary" className="w-fit">
                          {item.name}
                        </Badge>
                      </TableCell>
                      <TableCell>
                        {
                          RESOURCE_TYPE.find((resource) => resource.value === item.type.toString())
                            ?.label
                        }
                      </TableCell>
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          ) : (
            <div className="flex flex-col items-center justify-center rounded-lg border border-dashed bg-muted/20 px-6 py-10 text-center">
              <div className="mx-auto flex h-10 w-10 items-center justify-center rounded-full bg-primary/10">
                <KeyRound className="h-5 w-5 text-primary" />
              </div>
              <p className="mt-3 text-sm font-medium text-foreground">
                {t("ADD_ORGANIZATION_PERMISSION.NO_PERMISSIONS_ADDED")}
              </p>
              <p className="mt-1 text-xs text-muted-foreground">
                {t("ADD_ORGANIZATION_PERMISSION.OPTIONAL_HINT")}
              </p>
            </div>
          ))}
        <div className="flex items-center justify-end">
          {!isLoading && data && data.totalCount > filter.pageSize && (
            <Pagination
              page={filter.page}
              pageSize={filter.pageSize}
              onChange={(page) => setFilter((prev) => ({ ...prev, page }))}
              totalCount={data.totalCount}
            />
          )}
        </div>
        <DialogFooter>
          <DialogClose asChild>
            <Button variant="outline" size="default">
              {t("common:CANCEL")}
            </Button>
          </DialogClose>
          <Button
            size="default"
            disabled={newlySelectedPermissions.length === 0 && deselectedPermissions.length === 0}
            onClick={() => {
              onAdd(finalSelection);
              reset();
              setOpen(false);
              setTimeout(() => onSave?.(), 0);
            }}
          >
            {t("common:SAVE")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
};
