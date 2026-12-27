import { useState } from "react";
import { X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { useGrantScope } from "@blocks-idp/iam/hooks/use-grant-scope";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { AddRole } from "@/modules/logic/function-app/components/settings-editor/who-can-call/add-role";
import { useRoleAccessChange } from "@/modules/logic/function-app/hooks/use-function-access";
import type { IFunctionAccessPanel } from "@/modules/logic/function-app/types/function-access.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { useCan } from "@/lib/feature-access/feature-access-context";

const FORBIDDEN = 403;

interface IRoleAccessProps {
  functionId: string;
  organizationId: string;
  panel: IFunctionAccessPanel;
}

/** Why the caller cannot change roles here, or undefined. IAM decides in the end; this only avoids a refused call. */
const useReadOnlyReason = (panel: IFunctionAccessPanel, refused: string | undefined) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { canPutOnRole } = useGrantScope();
  // Giving roles access calls the roles' API: `roles::manage` (SPEC37 Appendix B).
  const canManageRoles = useCan()("roles", "manage");
  if (!panel.registered || !panel.permissionId) return t("WHO_CAN_CALL.NOT_SAVED");
  if (refused) return refused;
  if (!canManageRoles) return t("WHO_CAN_CALL.READ_ONLY");
  return canPutOnRole(panel.resource ?? "") ? undefined : t("WHO_CAN_CALL.READ_ONLY");
};

/** "Roles with access": how many have it, the ones that do as removable chips, and "Add role". */
export const RoleAccess = ({ functionId, organizationId, panel }: Readonly<IRoleAccessProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { roleEditBlock } = useGrantScope();
  const [refused, setRefused] = useState<string>();
  const [failed, setFailed] = useState<string>();
  const change = useRoleAccessChange(functionId, organizationId, panel.permissionId);
  const readOnly = useReadOnlyReason(panel, refused);

  const apply = (slug: string, give: boolean) => {
    const blocked = roleEditBlock({ slug });
    if (blocked) {
      setFailed(blocked);
      return;
    }
    setFailed(undefined);
    change.mutateAsync({ slug, give }).catch((error: unknown) => {
      const info = errorInfo(error);
      if (info.status === FORBIDDEN) setRefused(t("WHO_CAN_CALL.READ_ONLY"));
      else setFailed(t("WHO_CAN_CALL.ROLE_FAILED", { reason: info.message ?? "" }));
    });
  };

  return (
    <div className="se-field">
      <div className="se-chips" data-testid="roles-chips">
        {panel.rolesWithAccessTotal === 0 && (
          <span className="se-hint">{t("WHO_CAN_CALL.ROLES_EMPTY")}</span>
        )}
        {panel.rolesWithAccess.map((role) => (
          <span key={role.slug} className="se-tag" title={role.slug}>
            <span>{role.name}</span>
            <button
              type="button"
              className="se-link"
              aria-label={t("WHO_CAN_CALL.REMOVE_ROLE", { name: role.name })}
              disabled={readOnly !== undefined || change.isPending}
              onClick={() => apply(role.slug, false)}
            >
              <X size={11} aria-hidden />
            </button>
          </span>
        ))}
        {panel.rolesWithAccessTotal > panel.rolesWithAccess.length && (
          <span className="se-hint">
            {t("WHO_CAN_CALL.ROLES_MORE", {
              count: panel.rolesWithAccessTotal - panel.rolesWithAccess.length,
            })}
          </span>
        )}
      </div>
      <AddRole
        functionId={functionId}
        organizationId={organizationId}
        disabled={readOnly !== undefined || change.isPending}
        onAdd={(role) => apply(role.slug, true)}
      />
      {readOnly && (
        <span className="se-hint se-warn" data-testid="roles-read-only">
          {readOnly}
        </span>
      )}
      {failed && <span className="se-hint se-err">{failed}</span>}
      <span className="se-hint se-role-note">{t("WHO_CAN_CALL.ROLE_NOTE")}</span>
    </div>
  );
};
