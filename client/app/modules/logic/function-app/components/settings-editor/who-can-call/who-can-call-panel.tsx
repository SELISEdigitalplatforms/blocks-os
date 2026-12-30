import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { Segments } from "@/modules/logic/function-app/components/settings-editor/controls";
import {
  privateKindOf,
  resourceOf,
  type CallerMode,
} from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import { PermissionStatus } from "@/modules/logic/function-app/components/settings-editor/who-can-call/permission-status";
import { RoleAccess } from "@/modules/logic/function-app/components/settings-editor/who-can-call/role-access";
import { usePrivateAccess } from "@/modules/logic/function-app/components/settings-editor/who-can-call/use-private-access";
import {
  DEFAULT_ORGANIZATION,
  useFunctionAccessPanel,
  useOrganizationOptions,
} from "@/modules/logic/function-app/hooks/use-function-access";
import { usePermissionLookup } from "@/modules/logic/function-app/hooks/use-function-permission";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

interface IWhoCanCallProps {
  functionId: string;
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

/** Compact picker for the block header. Only rendered when the project has more than the default organization. */
const OrganizationPicker = ({ value, options, onChange }: Readonly<{ value: string; options: { value: string; label: string }[]; onChange: (value: string) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="se-org-pick">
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

/** Roles holding the permission, live, per organization. Waits until the saved draft names this resource. */
const RolesWithAccess = ({ functionId, resource }: Readonly<{ functionId: string; resource: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [organizationId, setOrganizationId] = useState(DEFAULT_ORGANIZATION);
  const organizations = useOrganizationOptions();
  const options = organizations.data ?? [];
  const multiOrg = options.length > 1;
  const query = useFunctionAccessPanel(functionId, organizationId, resource);
  const panel = query.data?.resource === resource ? query.data : undefined;
  return (
    <>
      <div className="se-row se-roles-head">
        <span className="se-label">{t("WHO_CAN_CALL.ROLES_TITLE")}</span>
        {multiOrg && <OrganizationPicker value={organizationId} options={options} onChange={setOrganizationId} />}
      </div>
      {query.isError && <span className="se-hint se-err">{t("WHO_CAN_CALL.STATUS_ERROR")}</span>}
      {!query.isError && !panel && <span className="se-hint">{t("WHO_CAN_CALL.STATUS_LOADING")}</span>}
      {panel && <RoleAccess functionId={functionId} organizationId={organizationId} panel={panel} />}
    </>
  );
};

const NOTE_KEYS = { public: "WHO_CAN_CALL.PUBLIC_NOTE", "signed-in": "WHO_CAN_CALL.SIGNED_IN_NOTE", private: "WHO_CAN_CALL.PRIVATE_NOTE" } as const;

/** "Who can call it": Public, Signed-in, or Restricted = callers holding the function's IAM permission (directly or by a role). */
export const WhoCanCall = ({ functionId, settings, onChange }: Readonly<IWhoCanCallProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const access = usePrivateAccess({ functionId, settings, onChange });
  const kind = privateKindOf(settings);
  const resource = resourceOf(settings);
  const lookup = usePermissionLookup(resource ? [resource] : [], access.mode === "private");
  const found = resource && lookup.data ? (lookup.data.get(resource) ?? null) : undefined;

  return (
    <>
      <div className="se-field">
        <span className="se-label">{t("SETTINGS_TAB.WHO")}</span>
        <div className="w-fit">
          <Segments<CallerMode>
            label={t("SETTINGS_TAB.WHO")}
            value={access.mode}
            options={[
              { value: "public", label: t("WHO_CAN_CALL.MODE_PUBLIC") },
              { value: "signed-in", label: t("WHO_CAN_CALL.MODE_SIGNED_IN") },
              {
                value: "private",
                label: t("WHO_CAN_CALL.MODE_PRIVATE"),
                disabled: access.blocked,
                hint: t("WHO_CAN_CALL.NO_RIGHTS"),
              },
            ]}
            onChange={access.choose}
          />
        </div>
        <span className="se-hint">{t(NOTE_KEYS[access.mode])}</span>
        {access.blocked && (
          <span className="se-hint se-warn" data-testid="private-blocked">
            {t("WHO_CAN_CALL.NO_RIGHTS")}
          </span>
        )}
        {access.mode !== "private" && resource && (
          <span className="se-hint" data-testid="public-keeps-permission">
            {t("WHO_CAN_CALL.PUBLIC_KEEPS", { name: resource })}
          </span>
        )}
      </div>
      {access.mode === "private" && (
        <section className="se-card" aria-label={t("WHO_CAN_CALL.TITLE")}>
          <PermissionStatus
            kind={kind}
            resource={resource}
            found={found}
            lookupFailed={lookup.isError}
            isCreating={access.isCreating}
            failure={access.failure}
            readOnly={access.readOnly}
            onRetry={access.retry}
          />
          {resource && found && <RolesWithAccess functionId={functionId} resource={resource} />}
        </section>
      )}
    </>
  );
};
