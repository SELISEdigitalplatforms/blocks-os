import { Link } from "react-router";
import { AlertTriangle, Check, ExternalLink } from "lucide-react";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, OS_SECRETS_PATH } from "@/modules/logic/function-app/constants/function-app.constant";
import { UsedBy } from "@/modules/logic/function-app/components/settings-editor/sections/used-by";
import { useAllowSecret } from "@/modules/logic/function-app/hooks/use-config-status";
import type { ISecretRow } from "@/modules/logic/function-app/hooks/use-project-config";
import type { SecretReason } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

const NOT_SET_REASONS: Partial<Record<SecretReason, string>> = {
  missing: "SETTINGS_TAB.SECRET_MISSING",
  notAllowed: "SETTINGS_TAB.SECRET_NOT_ALLOWED",
  duplicate: "SETTINGS_TAB.SECRET_DUPLICATE",
};

/** Set / Not set (with the reason for a secret); "…" while the status loads. */
export const StatusCell = ({ isSet, reason }: Readonly<{ isSet: boolean | null; reason?: SecretReason | null }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (isSet === null) return <span className="se-hint">…</span>;
  if (isSet) {
    return (
      <span className="se-row se-ok">
        <Check size={13} aria-hidden />
        <span>{t("SETTINGS_TAB.SET")}</span>
      </span>
    );
  }
  return (
    <span className="se-row se-warn se-label">
      <AlertTriangle size={13} aria-hidden />
      <span>{t((reason && NOT_SET_REASONS[reason]) || "SETTINGS_TAB.NOT_SET")}</span>
    </span>
  );
};

const SecretsLink = ({ label, icon = true }: Readonly<{ label: string; icon?: boolean }>) => {
  const scoped = useScopedPath();
  return (
    <Link to={scoped(OS_SECRETS_PATH)} className="se-btn" data-variant="secondary">
      <span>{label}</span>
      {icon && <ExternalLink size={12} aria-hidden />}
    </Link>
  );
};

/** What to do about a secret that is not set: add it (opens Secrets & Configs), allow it, or fix the two with one name. */
const SecretAction = ({ row }: Readonly<{ row: ISecretRow }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const allow = useAllowSecret();
  if (row.reason === "notAllowed") {
    const submit = async () => {
      try {
        await allow.mutateAsync(row.name);
      } catch (error) {
        showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
      }
    };
    return (
      <button type="button" className="se-btn" data-variant="secondary" disabled={allow.isPending} aria-label={t("SETTINGS_TAB.ALLOW_SECRET_NAME", { name: row.name })} onClick={() => submit()}>
        {t("SETTINGS_TAB.ALLOW_SECRET")}
      </button>
    );
  }
  if (row.reason === "duplicate") return <SecretsLink label={t("SETTINGS_TAB.OPEN_SECRETS_SHORT")} />;
  return <SecretsLink label={t("SETTINGS_TAB.ADD_SECRET")} />;
};

/** Secrets the code reads: name, Set / Not set and who reads it. Never a value. */
export const SecretsTable = ({ rows }: Readonly<{ rows: ISecretRow[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (rows.length === 0) return <span className="se-hint">{t("SETTINGS_TAB.NO_SECRETS")}</span>;
  return (
    <table className="se-table" aria-label={t("SETTINGS_TAB.SECRETS")}>
      <thead>
        <tr>
          <th scope="col">{t("SETTINGS_TAB.COL_NAME")}</th>
          <th scope="col">{t("SETTINGS_TAB.COL_STATUS")}</th>
          <th scope="col">{t("SETTINGS_TAB.COL_USED_BY")}</th>
          <th scope="col">
            <span className="sr-only">{t("SETTINGS_TAB.COL_ACTIONS")}</span>
          </th>
        </tr>
      </thead>
      <tbody>
        {rows.map((row) => (
          <tr key={row.name}>
            <td className="se-mono se-value">
              <code>{row.name}</code>
            </td>
            <td>
              <StatusCell isSet={row.isSet} reason={row.reason} />
            </td>
            <td>
              <UsedBy ids={row.usedBy} />
            </td>
            <td className="se-row-actions">{row.isSet === false && <SecretAction row={row} />}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
};
