import { useState } from "react";
import { Link } from "react-router";
import { Search, TriangleAlert } from "lucide-react";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useDebounce } from "@/modules/logic/hooks/use-debounce";
import { useAccessUserSearch } from "@/modules/logic/function-app/hooks/use-function-access";
import { loadMoreOnScroll } from "@/modules/logic/function-app/components/settings-editor/who-can-call/role-access";
import type { IFunctionAccessPanel } from "@/modules/logic/function-app/types/function-access.types";

const SEARCH_DELAY_MS = 300;

interface IDirectUsersProps {
  functionId: string;
  organizationId: string;
  panel: IFunctionAccessPanel;
}

/** "Users with direct access": read-only here, searched and paged on the server; managed in IAM. */
export const DirectUsers = ({ functionId, organizationId, panel }: Readonly<IDirectUsersProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const [search, setSearch] = useState("");
  const debounced = useDebounce(search, SEARCH_DELAY_MS);
  const users = useAccessUserSearch(functionId, organizationId, debounced, panel.registered && panel.directUserTotal > 0);
  const items = users.data?.pages.flatMap((page) => page.items) ?? [];
  const manage = panel.permissionId ? scoped(`iam/permission-detail/${panel.permissionId}`) : scoped("iam/users");

  return (
    <div className="se-field">
      <div className="se-row justify-between flex-wrap">
        <span className="se-label">{t("WHO_CAN_CALL.USERS_TITLE")}</span>
        <Link to={manage} className="text-xs text-primary hover:underline">
          {t("WHO_CAN_CALL.MANAGE_IN_IAM")}
        </Link>
      </div>
      <span className="se-hint" data-testid="users-count">
        {t("WHO_CAN_CALL.USERS_COUNT", { count: panel.directUserTotal })}
      </span>
      {panel.directUserTotal > 0 && (
        <>
          <div className="se-row se-input">
            <Search size={13} aria-hidden />
            <input
              className="se-tag-input"
              aria-label={t("WHO_CAN_CALL.SEARCH_USERS")}
              placeholder={t("WHO_CAN_CALL.SEARCH_USERS")}
              value={search}
              onChange={(event) => setSearch(event.target.value)}
            />
          </div>
          <ul className="se-list se-scroll" onScroll={(event) => loadMoreOnScroll(event, users)} data-testid="user-results">
            {items.map((user) => (
              <li key={user.id} className="se-mw-row justify-between">
                <span className="flex flex-col">
                  <span>{user.name}</span>
                  {user.email && <span className="se-hint">{user.email}</span>}
                </span>
                <span className="se-hint">{t("WHO_CAN_CALL.ORG", { id: organizationId })}</span>
              </li>
            ))}
          </ul>
          {items.length === 0 && !users.isFetching && <span className="se-hint">{t("WHO_CAN_CALL.NO_USERS_MATCH")}</span>}
        </>
      )}
      <div className="se-note">
        <TriangleAlert size={13} aria-hidden className="se-warn shrink-0" />
        <span>{t("WHO_CAN_CALL.TOKEN_NOTE")}</span>
      </div>
    </div>
  );
};
