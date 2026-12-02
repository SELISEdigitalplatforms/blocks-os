import { useT } from "@seliseblocks/genesis-os";
import { useIamPermissions, useIamRoles } from "@/modules/logic/proxy/hooks/use-iam-access-options";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import {
  ChipPicker,
  type IPickerOption,
} from "@/modules/logic/function-app/components/settings-editor/chip-picker";
import { Segments } from "@/modules/logic/function-app/components/settings-editor/controls";
import {
  MAX_ACCESS_CHARS,
  MAX_ACCESS_ITEMS,
  accessOf,
  describeAccess,
  setAccess,
} from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import type {
  AccessMatch,
  IFunctionSettings,
} from "@/modules/logic/function-app/types/settings.types";

interface IAccessRulesProps {
  settings: IFunctionSettings;
  onChange: (patch: Partial<IFunctionSettings>) => void;
}

interface IAccessListProps {
  label: string;
  addLabel: string;
  matchLabel: string;
  values: string[];
  match: AccessMatch;
  options: readonly IPickerOption[];
  isLoading: boolean;
  isError: boolean;
  onValues: (values: string[]) => void;
  onMatch: (match: AccessMatch) => void;
}

/** One list (roles or permissions): its chips, "+ Add …", and "Caller needs any / all of these". */
const AccessList = ({
  label,
  addLabel,
  matchLabel,
  values,
  match,
  options,
  isLoading,
  isError,
  onValues,
  onMatch,
}: Readonly<IAccessListProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="se-field">
      <span className="se-label">{label}</span>
      <ChipPicker
        label={label}
        addLabel={addLabel}
        values={values}
        options={options}
        onChange={onValues}
        allowCustom
        isLoading={isLoading}
        isError={isError}
        max={MAX_ACCESS_ITEMS}
        maxChars={MAX_ACCESS_CHARS}
      />
      {values.length > 1 && (
        <div className="w-fit">
          <Segments<AccessMatch>
            label={matchLabel}
            value={match}
            options={[
              { value: "any", label: t("ACCESS.MATCH_ANY") },
              { value: "all", label: t("ACCESS.MATCH_ALL") },
            ]}
            onChange={onMatch}
          />
        </div>
      )}
    </div>
  );
};

/**
 * "Only allow some users": roles and permissions the caller's token must carry, from the project's IAM lists (the
 * role slug and the permission key are stored, the display name is shown). Signed-in callers only.
 */
export const AccessRules = ({ settings, onChange }: Readonly<IAccessRulesProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const roles = useIamRoles();
  const permissions = useIamPermissions();
  const view = accessOf(settings);
  const labels = new Map(
    [...(roles.data ?? []), ...(permissions.data ?? [])].map((option) => [
      option.value,
      option.label,
    ]),
  );
  const update = (change: Parameters<typeof setAccess>[1]) => onChange(setAccess(settings, change));

  return (
    <section className="se-card" aria-label={t("ACCESS.TITLE")}>
      <div className="se-row justify-between flex-wrap">
        <span className="se-label">{t("ACCESS.TITLE")}</span>
        {view.roles.length > 0 && view.permissions.length > 0 && (
          <Segments<"or" | "and">
            label={t("ACCESS.COMBINE")}
            value={view.combine}
            options={[
              { value: "or", label: t("ACCESS.OR") },
              { value: "and", label: t("ACCESS.AND") },
            ]}
            onChange={(combine) => update({ combine })}
          />
        )}
      </div>
      <AccessList
        label={t("ACCESS.ROLES")}
        addLabel={t("ACCESS.ADD_ROLE")}
        matchLabel={t("ACCESS.ROLE_MATCH")}
        values={view.roles}
        match={view.roleMatch}
        options={roles.data ?? []}
        isLoading={roles.isLoading}
        isError={roles.isError}
        onValues={(next) => update({ roles: next })}
        onMatch={(roleMatch) => update({ roleMatch })}
      />
      <AccessList
        label={t("ACCESS.PERMISSIONS")}
        addLabel={t("ACCESS.ADD_PERMISSION")}
        matchLabel={t("ACCESS.PERMISSION_MATCH")}
        values={view.permissions}
        match={view.permissionMatch}
        options={permissions.data ?? []}
        isLoading={permissions.isLoading}
        isError={permissions.isError}
        onValues={(next) => update({ permissions: next })}
        onMatch={(permissionMatch) => update({ permissionMatch })}
      />
      <p className="se-hint" data-testid="access-summary">
        {describeAccess(view, (value) => labels.get(value) ?? value, t)}
      </p>
    </section>
  );
};
