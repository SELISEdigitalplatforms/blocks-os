import { useEffect, useRef, useState } from "react";
import { Link } from "react-router";
import { AlertTriangle, Check, ExternalLink } from "lucide-react";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, OS_SECRETS_PATH } from "@/modules/logic/function-app/constants/function-app.constant";
import { useAllowSecret, useSetConfigValue } from "@/modules/logic/function-app/components/settings-editor/hooks/use-config-status";
import type { SecretReason } from "@/modules/logic/function-app/services/function-app.service";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";

export interface IConfigRow {
  name: string;
  kind: "config" | "secret";
  /** null while the status loads or could not be read. */
  isSet: boolean | null;
  /** Secrets only: why it is not set. */
  reason?: SecretReason | null;
  /** The shared file (init.ts, a middleware) that reads it; unset when the function's own code does. */
  from?: string;
}

interface IConfigSectionProps {
  rows: IConfigRow[];
  isError: boolean;
}

const ValueEditor = ({ name, onDone }: Readonly<{ name: string; onDone: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [value, setValue] = useState("");
  const save = useSetConfigValue();
  const id = `se-config-${name}`;
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => input.current?.focus(), []);

  const submit = async () => {
    try {
      await save.mutateAsync({ key: name, value });
      onDone();
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
    }
  };

  return (
    <div className="se-env-edit">
      <label htmlFor={id}>
        {t("SETTINGS_TAB.VALUE_FOR")} <strong className="se-mono">{name}</strong>
      </label>
      <input
        id={id}
        className="se-input se-mono"
        value={value}
        ref={input}
        onChange={(event) => setValue(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === "Enter") submit().catch(() => undefined);
          if (event.key === "Escape") onDone();
        }}
      />
      <div className="se-row">
        <button type="button" className="se-btn" disabled={save.isPending} onClick={() => submit()}>
          {t("common:SAVE")}
        </button>
        <button type="button" className="se-btn" data-variant="secondary" onClick={onDone}>
          {t("common:CANCEL")}
        </button>
        <span className="se-hint ml-auto">{t("SETTINGS_TAB.SAME_FOR_ALL")}</span>
      </div>
    </div>
  );
};

const NOT_SET_REASONS: Partial<Record<SecretReason, string>> = {
  missing: "SETTINGS_TAB.SECRET_MISSING",
  notAllowed: "SETTINGS_TAB.SECRET_NOT_ALLOWED",
  duplicate: "SETTINGS_TAB.SECRET_DUPLICATE",
};

const StatusCell = ({ row }: Readonly<{ row: IConfigRow }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (row.isSet === null) return <span className="se-hint">…</span>;
  if (row.isSet) {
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
      <span>{t((row.reason && NOT_SET_REASONS[row.reason]) || "SETTINGS_TAB.NOT_SET")}</span>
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

/** What to do about a secret that is not set: add it, allow it, or fix the two with one name. */
const SecretAction = ({ row }: Readonly<{ row: IConfigRow }>) => {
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

/** Config & secrets: the names this function reads, whether each has a value, and adding a missing config value. */
export const ConfigSection = ({ rows, isError }: Readonly<IConfigSectionProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const [editing, setEditing] = useState<string | null>(null);
  const missingConfig = rows.filter((row) => row.kind === "config" && row.isSet === false).length;
  const missingSecrets = rows.filter((row) => row.kind === "secret" && row.isSet === false).length;

  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.CONFIG")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.CONFIG_HINT")}</p>
      {missingConfig + missingSecrets > 0 && (
        <div className="se-note">
          <AlertTriangle size={14} className="se-warn" aria-hidden />
          <span>{t("SETTINGS_TAB.NOT_SET_WARNING", { secrets: missingSecrets, config: missingConfig })}</span>
        </div>
      )}
      {isError && <span className="se-err">{t("SETTINGS_TAB.STATUS_FAILED")}</span>}
      {rows.length === 0 && <span className="se-hint">{t("SETTINGS_TAB.NO_NAMES")}</span>}
      <div>
        {rows.map((row) => (
          <div key={`${row.kind}:${row.name}`}>
            <div className="se-env-row">
              <code className="se-mono">{row.name}</code>
              <span className="se-pill">{row.kind === "config" ? t("ENV.CONFIG") : t("ENV.SECRET")}</span>
              {row.from && <span className="se-hint se-mono">{t("SETTINGS_TAB.READ_BY_FILE", { file: row.from })}</span>}
              <span className="ml-auto">
                <StatusCell row={row} />
              </span>
              {row.isSet === false && row.kind === "config" && editing !== row.name && (
                <button type="button" className="se-btn" data-variant="secondary" onClick={() => setEditing(row.name)}>
                  {t("SETTINGS_TAB.ADD_VALUE")}
                </button>
              )}
              {row.isSet === false && row.kind === "secret" && <SecretAction row={row} />}
            </div>
            {editing === row.name && <ValueEditor name={row.name} onDone={() => setEditing(null)} />}
          </div>
        ))}
      </div>
      <p className="se-hint">{withCode(t("SETTINGS_TAB.READ_IN_CODE"))}</p>
      <p className="se-hint">{t("SETTINGS_TAB.RUNTIME_NAMES")}</p>
      <Link to={scoped(OS_SECRETS_PATH)} className="se-link se-row w-fit">
        <span>{t("SETTINGS_TAB.OPEN_SECRETS")}</span>
        <ExternalLink size={12} aria-hidden />
      </Link>
    </div>
  );
};
