import { useState, type UIEvent } from "react";
import { Search, X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { useGrantScope } from "@blocks-idp/iam/hooks/use-grant-scope";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDebounce } from "@/modules/logic/hooks/use-debounce";
import {
  useAccessRoleSearch,
  useRoleAccessChange,
} from "@/modules/logic/function-app/hooks/use-function-access";
import type { IAccessRole, IFunctionAccessPanel } from "@/modules/logic/function-app/types/function-access.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

const SEARCH_DELAY_MS = 300;
const FORBIDDEN = 403;

interface IRoleAccessProps {
  functionId: string;
  organizationId: string;
  panel: IFunctionAccessPanel;
}

/** Loads the next page when the list is scrolled near its end. */
export const loadMoreOnScroll = (event: UIEvent<HTMLElement>, more: { hasNextPage: boolean; isFetchingNextPage: boolean; fetchNextPage: () => unknown }) => {
  const box = event.currentTarget;
  if (box.scrollHeight - box.scrollTop - box.clientHeight < 40 && more.hasNextPage && !more.isFetchingNextPage) more.fetchNextPage();
};

/** Why the caller cannot change roles here, or undefined. IAM decides in the end; this only avoids a refused call. */
const useReadOnlyReason = (panel: IFunctionAccessPanel, refused: string | undefined) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { canPutOnRole } = useGrantScope();
  if (!panel.registered || !panel.permissionId) return t("WHO_CAN_CALL.NOT_SAVED");
  if (refused) return refused;
  return canPutOnRole(panel.resource ?? "") ? undefined : t("WHO_CAN_CALL.READ_ONLY");
};

interface IAddRoleProps {
  functionId: string;
  organizationId: string;
  disabled: boolean;
  onAdd: (role: IAccessRole) => void;
}

/** "Add role": a server-side search of the organization's roles, paged; more load as the list scrolls. */
const AddRole = ({ functionId, organizationId, disabled, onAdd }: Readonly<IAddRoleProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [search, setSearch] = useState("");
  const debounced = useDebounce(search, SEARCH_DELAY_MS);
  const roles = useAccessRoleSearch(functionId, organizationId, debounced, !disabled && debounced.trim().length > 0);
  const items = roles.data?.pages.flatMap((page) => page.items) ?? [];
  const total = roles.data?.pages[0]?.total ?? 0;
  return (
    <div className="se-field">
      <div className="se-row se-input">
        <Search size={13} aria-hidden />
        <input
          className="se-tag-input"
          aria-label={t("WHO_CAN_CALL.ADD_ROLE_SEARCH")}
          placeholder={t("WHO_CAN_CALL.ADD_ROLE_SEARCH")}
          value={search}
          disabled={disabled}
          onChange={(event) => setSearch(event.target.value)}
        />
      </div>
      {debounced.trim().length > 0 && (
        <>
          <ul className="se-results se-scroll" onScroll={(event) => loadMoreOnScroll(event, roles)} data-testid="role-results">
            {items.map((role) => (
              <li key={role.slug}>
                <button type="button" disabled={role.hasAccess} onClick={() => onAdd(role)}>
                  <span className="flex flex-col">
                    <span>{role.name}</span>
                    <span className="se-hint se-mono">{role.slug}</span>
                  </span>
                  <span className="se-hint">{role.hasAccess ? t("WHO_CAN_CALL.HAS_ACCESS") : t("WHO_CAN_CALL.ADD")}</span>
                </button>
              </li>
            ))}
          </ul>
          <span className="se-hint">
            {items.length === 0 && !roles.isFetching ? t("WHO_CAN_CALL.NO_ROLES_MATCH") : t("WHO_CAN_CALL.ROLES_MATCH", { shown: items.length, total })}
          </span>
        </>
      )}
    </div>
  );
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
      <span className="se-hint" data-testid="roles-count">
        {t("WHO_CAN_CALL.ROLES_COUNT", { count: panel.rolesWithAccessTotal, total: panel.roleTotal })}
      </span>
      <div className="se-chips">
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
          <span className="se-hint">{t("WHO_CAN_CALL.ROLES_MORE", { count: panel.rolesWithAccessTotal - panel.rolesWithAccess.length })}</span>
        )}
      </div>
      <AddRole functionId={functionId} organizationId={organizationId} disabled={readOnly !== undefined || change.isPending} onAdd={(role) => apply(role.slug, true)} />
      {readOnly && <span className="se-hint se-warn" data-testid="roles-read-only">{readOnly}</span>}
      {failed && <span className="se-hint se-err">{failed}</span>}
      <span className="se-hint">{t("WHO_CAN_CALL.ROLE_NOTE")}</span>
    </div>
  );
};
