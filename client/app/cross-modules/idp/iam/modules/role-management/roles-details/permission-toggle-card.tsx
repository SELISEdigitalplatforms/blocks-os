import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/components/ui-kits/tooltip/tooltip";
import { cn } from "@/lib/utils";
import { PERMISSION_SEVERITY_OPTIONS, ResourceType } from "@blocks-idp/iam/models/permission";
import { BadgeAlert, BadgeCheck } from "lucide-react";
import { useMemo } from "react";
import { PermissionState, useRoleDetailsStore } from "./role-details-state";
import { getGrantPermissionTooltip } from "@blocks-idp/iam/utils/grant-scope";
import { functionIdOf } from "./function-permissions";
/** "Open function": the settings of the function whose `access.resource` this permission is. */
const OpenFunctionLink = ({ functionId }: Readonly<{ functionId: string }>) => {
  const { t } = useT("os.idp.roles");
  const scoped = useScopedPath();
  return (
    <Link
      to={scoped(`functions/${functionId}`)}
      className="shrink-0 whitespace-nowrap text-xs text-primary hover:underline"
      onClick={(event) => event.stopPropagation()}
    >
      {t("PERMISSION_TOGGLE_CARD.OPEN_FUNCTION")}
    </Link>
  );
};

type PermissionToggleCardProps = {
  permission: PermissionState;
  checked: boolean;
  onCheckedChange?(checked: import("@radix-ui/react-checkbox").CheckedState): void;
  id: string;
  hasDependentPermissions?: boolean;
  isAllDependentPermissionsChecked?: boolean;
};
export const PermissionToggleCard = ({
  permission,
  checked,
  onCheckedChange,
  id,
  hasDependentPermissions,
  isAllDependentPermissionsChecked,
}: PermissionToggleCardProps) => {
  const { t } = useT("os.idp.roles");
  const functionId = functionIdOf(permission);
  const isEditMode = useRoleDetailsStore((state) => state.isEditMode);
  // A permission the caller does not hold can be neither added nor removed.
  const isLocked = useRoleDetailsStore(
    (state) =>
      Boolean(state.grantableResources) && !state.grantableResources?.has(permission.resource),
  );
  const permissionSeverity = useMemo(() => {
    return PERMISSION_SEVERITY_OPTIONS.find(
      (option) => option.value === permission.permissionSeverity,
    );
  }, [permission.permissionSeverity]);
  const card = (
    <div
      className={cn(
        "flex items-center justify-between gap-3 rounded-md border p-3 cursor-pointer **:cursor-[inherit]",
        (!isEditMode || isLocked) && "cursor-not-allowed",
        isLocked && "opacity-60",
      )}
    >
      <Checkbox
        checked={checked}
        onCheckedChange={onCheckedChange}
        id={id}
        disabled={!isEditMode || isLocked}
        className=" shrink-0"
      />
      <label
        htmlFor={isEditMode && !isLocked ? id : undefined}
        className={cn(
          "w-full h-full font-medium text-foreground flex flex-1 flex-col md:flex-row gap-2",
          (!isEditMode || isLocked) && "pointer-events-none",
        )}
      >
        <div className="min-w-0 flex-1">
          <div className="flex items-center gap-1">
            <h5>{permission.name}</h5>
            {hasDependentPermissions && (
              <TooltipProvider>
                <Tooltip>
                  <TooltipTrigger>
                    {isAllDependentPermissionsChecked ? (
                      <BadgeCheck className="text-green-600 h-3.5 w-3.5" />
                    ) : (
                      <BadgeAlert className="text-yellow-600 h-3.5 w-3.5" />
                    )}
                  </TooltipTrigger>
                  <TooltipContent side="right">
                    {isAllDependentPermissionsChecked
                      ? t("PERMISSION_TOGGLE_CARD.ALL_DEPENDENTS_SELECTED")
                      : t("PERMISSION_TOGGLE_CARD.DEPENDENTS_MISSING")}
                  </TooltipContent>
                </Tooltip>
              </TooltipProvider>
            )}
          </div>
          <p className="mt-0.5 text-xs text-muted-foreground">
            {permission.description || t("PERMISSION_TOGGLE_CARD.NO_DESCRIPTION")}
          </p>
        </div>
        <div className="md:self-center space-x-2">
          <span
            className={cn(
              "rounded border px-2 py-0.5 text-[10px] font-semibold uppercase tracking-wide",
              permissionSeverity?.className,
              permissionSeverity?.bg,
            )}
          >
            {permissionSeverity?.label}
          </span>
          <span className="rounded border border-blue-200 bg-blue-50 px-2 py-0.5 text-[10px] font-semibold uppercase tracking-wide text-blue-700">
            {ResourceType[permission.type]}
          </span>
        </div>
      </label>
      {functionId && <OpenFunctionLink functionId={functionId} />}
    </div>
  );
  if (!isLocked || !isEditMode) return card;
  return (
    <TooltipProvider>
      <Tooltip>
        <TooltipTrigger asChild>{card}</TooltipTrigger>
        <TooltipContent side="top">{getGrantPermissionTooltip()}</TooltipContent>
      </Tooltip>
    </TooltipProvider>
  );
};
