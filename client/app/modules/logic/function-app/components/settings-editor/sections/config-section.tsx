import { useEffect, useRef, useState } from "react";
import { Link } from "react-router";
import { AlertTriangle, ExternalLink, Pencil, Plus, Trash2 } from "lucide-react";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { ConfirmDialog } from "@/components/confirm-dialog/confirm-dialog";
import { showErrorToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, OS_SECRETS_PATH } from "@/modules/logic/function-app/constants/function-app.constant";
import { SecretsTable } from "@/modules/logic/function-app/components/settings-editor/sections/secrets-table";
import { UsedBy } from "@/modules/logic/function-app/components/settings-editor/sections/used-by";
import { useRemoveConfigValue, useSetConfigValue } from "@/modules/logic/function-app/hooks/use-config-status";
import { useProjectConfig, type IConfigValueRow } from "@/modules/logic/function-app/hooks/use-project-config";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { withCode } from "@/modules/logic/function-app/utils/rich";

/** The server's rule for a config name (letters, digits, `.`, `_`, `-`; 1 to 128) and its limits. */
export const CONFIG_NAME_PATTERN = /^[A-Za-z0-9._-]{1,128}$/;
export const MAX_CONFIG_ENTRIES = 100;
export const MAX_CONFIG_VALUE_CHARS = 4096;

const useSaveValue = (onDone: () => void) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const save = useSetConfigValue();
  const submit = async (key: string, value: string) => {
    try {
      await save.mutateAsync({ key, value });
      onDone();
    } catch (error) {
      showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
    }
  };
  return { submit, isPending: save.isPending };
};

/** Inline editor of one value: Save / Cancel (Enter / Escape), with the note that a save is live on the next call. */
const ValueEditor = ({ name, initial, onDone }: Readonly<{ name: string; initial: string; onDone: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [value, setValue] = useState(initial);
  const { submit, isPending } = useSaveValue(onDone);
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => input.current?.focus(), []);

  return (
    <tr>
      <td colSpan={4}>
        <div className="se-edit-row">
      <label htmlFor={`se-config-${name}`}>
        {t("SETTINGS_TAB.VALUE_FOR")} <strong className="se-mono">{name}</strong>
      </label>
      <input
        id={`se-config-${name}`}
        className="se-input se-mono"
        value={value}
        maxLength={MAX_CONFIG_VALUE_CHARS}
        ref={input}
        onChange={(event) => setValue(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === "Enter") submit(name, value).catch(() => undefined);
          if (event.key === "Escape") onDone();
        }}
      />
      <div className="se-row">
        <button type="button" className="se-btn" disabled={isPending} onClick={() => submit(name, value)}>
          {t("common:SAVE")}
        </button>
        <button type="button" className="se-btn" data-variant="secondary" onClick={onDone}>
          {t("common:CANCEL")}
        </button>
        <span className="se-hint ml-auto">{t("SETTINGS_TAB.LIVE_NEXT_CALL")}</span>
      </div>
        </div>
      </td>
    </tr>
  );
};

interface IValueRowProps {
  row: IConfigValueRow;
  onEdit: () => void;
  onDelete: () => void;
}

const ValueRow = ({ row, onEdit, onDelete }: Readonly<IValueRowProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const inUse = row.usedBy.length > 0;
  const editLabel = t("SETTINGS_TAB.EDIT_VALUE", { name: row.name });
  const deleteLabel = t("SETTINGS_TAB.DELETE_VALUE", { name: row.name });
  const shownValue = row.value || <span className="se-hint">{t("SETTINGS_TAB.EMPTY_VALUE")}</span>;
  return (
    <tr>
      <td className="se-mono se-value" title={row.name}>
        <code>{row.name}</code>
      </td>
      <td className="se-value se-mono" title={row.value}>
        {row.isSet ? shownValue : <span className="se-warn se-label">{t("SETTINGS_TAB.NOT_SET")}</span>}
      </td>
      <td>
        <UsedBy ids={row.usedBy} />
      </td>
      <td className="se-row-actions">
        {row.isSet ? (
          <>
            <button type="button" className="se-icon-btn" aria-label={editLabel} title={editLabel} onClick={onEdit}>
              <Pencil size={13} aria-hidden />
            </button>
            <button
              type="button"
              className="se-icon-btn"
              aria-label={deleteLabel}
              title={inUse ? t("SETTINGS_TAB.DELETE_VALUE_IN_USE", { names: row.usedBy.join(", ") }) : deleteLabel}
              disabled={inUse}
              onClick={onDelete}
            >
              <Trash2 size={13} aria-hidden />
            </button>
          </>
        ) : (
          <button type="button" className="se-btn" data-variant="secondary" aria-label={t("SETTINGS_TAB.ADD_VALUE_FOR", { name: row.name })} onClick={onEdit}>
            {t("SETTINGS_TAB.ADD_VALUE")}
          </button>
        )}
      </td>
    </tr>
  );
};

/** The add row at the bottom: a name (the server's rule) and a value. */
const AddValueRow = ({ names }: Readonly<{ names: readonly string[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [name, setName] = useState("");
  const [value, setValue] = useState("");
  const { submit, isPending } = useSaveValue(() => {
    setName("");
    setValue("");
  });
  const key = name.trim();
  const full = names.length >= MAX_CONFIG_ENTRIES;
  let problem: string | null = null;
  if (key && !CONFIG_NAME_PATTERN.test(key)) problem = t("SETTINGS_TAB.NAME_RULE");
  else if (key && names.includes(key)) problem = t("SETTINGS_TAB.NAME_EXISTS");
  const canAdd = key !== "" && problem === null && !full && !isPending;

  return (
    <form
      className="se-edit-row max-w-[880px]"
      aria-label={t("SETTINGS_TAB.ADD_NEW_VALUE")}
      onSubmit={(event) => {
        event.preventDefault();
        if (canAdd) submit(key, value).catch(() => undefined);
      }}
    >
      <div className="se-row">
        <input className="se-input se-mono" placeholder={t("SETTINGS_TAB.NEW_NAME")} aria-label={t("SETTINGS_TAB.NEW_NAME")} maxLength={128} value={name} onChange={(event) => setName(event.target.value)} />
        <input className="se-input se-mono" placeholder={t("SETTINGS_TAB.NEW_VALUE")} aria-label={t("SETTINGS_TAB.NEW_VALUE")} maxLength={MAX_CONFIG_VALUE_CHARS} value={value} onChange={(event) => setValue(event.target.value)} />
        <button type="submit" className="se-btn" disabled={!canAdd}>
          <Plus size={13} aria-hidden />
          <span>{t("SETTINGS_TAB.ADD_VALUE")}</span>
        </button>
      </div>
      {problem && (
        <span className="se-err" role="alert">
          {problem}
        </span>
      )}
      {full && <span className="se-hint">{t("SETTINGS_TAB.CONFIG_FULL", { count: MAX_CONFIG_ENTRIES })}</span>}
    </form>
  );
};

/** Project page "Config & secrets": every config value with who reads it, the secrets the code reads, never a secret value. */
export const ConfigSection = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const project = useProjectConfig();
  const remove = useRemoveConfigValue();
  const [editing, setEditing] = useState<string | null>(null);
  const [pendingDelete, setPendingDelete] = useState<string | null>(null);
  const notSet = project.missingConfig.length + project.missingSecrets.length;

  const confirmDelete = async () => {
    if (!pendingDelete) return;
    try {
      await remove.mutateAsync(pendingDelete);
      setPendingDelete(null);
    } catch (error) {
      setPendingDelete(null);
      showErrorToast({ errors: errorInfo(error).message ?? t("FILES.SAVE_FAILED") });
    }
  };

  const values = () => {
    if (project.isLoading) return <span className="se-hint">{t("SETTINGS_TAB.LOADING")}</span>;
    if (project.config.length === 0) return <span className="se-hint">{t("SETTINGS_TAB.NO_NAMES")}</span>;
    return (
      <table className="se-table" aria-label={t("SETTINGS_TAB.CONFIG_VALUES")}>
        <thead>
          <tr>
            <th scope="col">{t("SETTINGS_TAB.COL_NAME")}</th>
            <th scope="col">{t("SETTINGS_TAB.COL_VALUE")}</th>
            <th scope="col">{t("SETTINGS_TAB.COL_USED_BY")}</th>
            <th scope="col">
              <span className="sr-only">{t("SETTINGS_TAB.COL_ACTIONS")}</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {project.config.map((row) =>
            editing === row.name ? (
              <ValueEditor key={row.name} name={row.name} initial={row.value ?? ""} onDone={() => setEditing(null)} />
            ) : (
              <ValueRow key={row.name} row={row} onEdit={() => setEditing(row.name)} onDelete={() => setPendingDelete(row.name)} />
            ),
          )}
        </tbody>
      </table>
    );
  };

  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.CONFIG")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.PROJECT_CONFIG_HINT")}</p>
      {notSet > 0 && (
        <div className="se-note" role="alert">
          <AlertTriangle size={14} className="se-warn" aria-hidden />
          <span>{t("SETTINGS_TAB.NOT_SET_WARNING", { secrets: project.missingSecrets.length, config: project.missingConfig.length })}</span>
        </div>
      )}
      {project.isError && (
        <span className="se-err" role="alert">
          {t("SETTINGS_TAB.STATUS_FAILED")}{" "}
          <button type="button" className="se-btn" data-variant="secondary" onClick={() => project.refetch()}>
            {t("APP_LOG.RETRY")}
          </button>
        </span>
      )}
      <h3 className="se-label">{t("SETTINGS_TAB.CONFIG_VALUES")}</h3>
      {values()}
      <AddValueRow names={project.config.map((row) => row.name)} />
      <h3 className="se-label">{t("SETTINGS_TAB.SECRETS")}</h3>
      <SecretsTable rows={project.secrets} />
      <p className="se-hint">{withCode(t("SETTINGS_TAB.READ_IN_CODE"))}</p>
      <p className="se-hint">{t("SETTINGS_TAB.RUNTIME_NAMES")}</p>
      <Link to={scoped(OS_SECRETS_PATH)} className="se-link se-row w-fit">
        <span>{t("SETTINGS_TAB.OPEN_SECRETS")}</span>
        <ExternalLink size={12} aria-hidden />
      </Link>
      <ConfirmDialog
        open={pendingDelete !== null}
        onOpenChange={(next) => !next && setPendingDelete(null)}
        title={t("SETTINGS_TAB.DELETE_VALUE_TITLE", { name: pendingDelete ?? "" })}
        description={t("SETTINGS_TAB.DELETE_VALUE_TEXT")}
        confirmLabel={t("TABLE.DELETE")}
        cancelLabel={t("common:CANCEL")}
        onConfirm={() => {
          confirmDelete().catch(() => undefined);
        }}
        isPending={remove.isPending}
        destructive
      />
    </div>
  );
};
