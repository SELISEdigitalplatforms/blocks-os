import { useState } from "react";
import { CircleCheck, Info } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import {
  DEFAULT_ORGANIZATION,
  useAccessUserSearch,
  useFunctionAccessPanel,
  useOrganizationOptions,
} from "@/modules/logic/function-app/hooks/use-function-access";
import { DirectUsers } from "@/modules/logic/function-app/components/settings-editor/who-can-call/direct-users";
import { ResourceField } from "@/modules/logic/function-app/components/settings-editor/who-can-call/resource-field";
import { RoleAccess } from "@/modules/logic/function-app/components/settings-editor/who-can-call/role-access";
import type { IFunctionAccessPanel } from "@/modules/logic/function-app/types/function-access.types";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

const NAMES_SHOWN = 3;

type Translate = (key: string, options?: Record<string, string | number>) => string;

interface IWhoCanCallPanelProps {
  functionId: string;
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

type PanelStatus = "loading" | "error" | "pending" | "archived" | "live";

/** Where the resource stands in IAM. "pending": not saved yet (the settings save a moment after a change). */
export const panelStatus = (resource: string, panel: IFunctionAccessPanel | undefined, isError: boolean): PanelStatus => {
  if (isError) return "error";
  if (!panel) return "loading";
  if (panel.resource !== resource) return "pending";
  if (panel.archived) return "archived";
  return panel.registered ? "live" : "pending";
};

const STATUS_KEYS: Record<PanelStatus, string> = {
  loading: "WHO_CAN_CALL.STATUS_LOADING",
  error: "WHO_CAN_CALL.STATUS_ERROR",
  pending: "WHO_CAN_CALL.STATUS_PENDING",
  archived: "WHO_CAN_CALL.STATUS_ARCHIVED",
  live: "WHO_CAN_CALL.STATUS_LIVE",
};

const listOf = (names: readonly string[], total: number) =>
  total > names.length ? `${names.slice(0, NAMES_SHOWN).join(", ")}, …` : names.slice(0, NAMES_SHOWN).join(", ");

/** "Who can call now": the roles and the direct users; everyone else gets 403. */
export const callersSummary = (panel: IFunctionAccessPanel, userNames: readonly string[], t: Translate) => {
  const roleCount = panel.rolesWithAccessTotal;
  const userCount = panel.directUserTotal;
  if (roleCount === 0 && userCount === 0) return t("WHO_CAN_CALL.SUMMARY_NOBODY");
  const roles = roleCount > 0
    ? t("WHO_CAN_CALL.SUMMARY_ROLES", { count: roleCount, names: listOf(panel.rolesWithAccess.map((role) => role.name), roleCount) })
    : t("WHO_CAN_CALL.SUMMARY_NO_ROLES");
  const users = userCount > 0
    ? t("WHO_CAN_CALL.SUMMARY_USERS", { count: userCount, names: listOf(userNames, userCount) })
    : t("WHO_CAN_CALL.SUMMARY_NO_USERS");
  return t("WHO_CAN_CALL.SUMMARY", { roles, users });
};

const OrganizationPicker = ({ value, onChange }: Readonly<{ value: string; onChange: (value: string) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const organizations = useOrganizationOptions();
  const options = organizations.data ?? [{ value: DEFAULT_ORGANIZATION, label: DEFAULT_ORGANIZATION }];
  return (
    <div className="se-row">
      <label htmlFor="se-access-org" className="se-hint">
        {t("WHO_CAN_CALL.ORGANIZATION")}
      </label>
      <select id="se-access-org" className="se-select" value={value} onChange={(event) => onChange(event.target.value)}>
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
    </div>
  );
};

const PanelBody = ({ functionId, organizationId, panel }: Readonly<{ functionId: string; organizationId: string; panel: IFunctionAccessPanel }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const users = useAccessUserSearch(functionId, organizationId, "", panel.registered && panel.directUserTotal > 0);
  const userNames = users.data?.pages[0]?.items.map((user) => user.name) ?? [];
  return (
    <>
      <RoleAccess functionId={functionId} organizationId={organizationId} panel={panel} />
      <DirectUsers functionId={functionId} organizationId={organizationId} panel={panel} />
      <div className="se-summary" data-testid="callers-summary">
        <span className="font-semibold">{t("WHO_CAN_CALL.SUMMARY_LABEL")}</span>
        <span>{callersSummary(panel, userNames, t)}</span>
      </div>
    </>
  );
};

/**
 * "Who can call it" = users with a permission: the IAM resource, whether it is live in IAM, the organization, the roles
 * with access (changed through IAM's role assign) and the users who hold it directly (read-only).
 */
export const WhoCanCallPanel = ({ functionId, settings, onChange }: Readonly<IWhoCanCallPanelProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [organizationId, setOrganizationId] = useState(DEFAULT_ORGANIZATION);
  const resource = settings.access?.resource ?? "";
  const query = useFunctionAccessPanel(functionId, organizationId, resource);
  const status = panelStatus(resource, query.data, query.isError);

  return (
    <section className="se-card" aria-label={t("WHO_CAN_CALL.TITLE")}>
      <ResourceField key={resource} value={resource} onCommit={(next) => onChange({ access: { resource: next } })} />
      <div className="se-status" data-status={status} data-testid="access-status">
        {status === "live" ? <CircleCheck size={13} aria-hidden className="se-ok" /> : <Info size={13} aria-hidden />}
        <span>{t(STATUS_KEYS[status])}</span>
      </div>
      <div className="se-row justify-between flex-wrap">
        <span className="se-label">{t("WHO_CAN_CALL.ROLES_TITLE")}</span>
        <OrganizationPicker value={organizationId} onChange={setOrganizationId} />
      </div>
      {query.data && status !== "pending" && <PanelBody functionId={functionId} organizationId={organizationId} panel={query.data} />}
    </section>
  );
};
