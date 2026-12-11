import { Link } from "react-router";
import { AlertTriangle, Check, CircleX } from "lucide-react";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { showLogs } from "@/modules/logic/function-app/components/app-log/app-log-request";
import { useSettingsNav, HOME_PAGE } from "@/modules/logic/function-app/components/settings-editor/settings-nav-store";
import { useProjectConfig } from "@/modules/logic/function-app/hooks/use-project-config";
import { usePackageList } from "@/modules/logic/function-app/hooks/use-package-list";
import { useNotificationConfigs } from "@/modules/logic/function-app/hooks/use-notification-configs";
import { notificationProblem, OS_NOTIFICATION_PATH, type NotificationProblem } from "@/modules/logic/function-app/utils/notify-scan";

type UseState = "set" | "not-set" | "not-added" | "loading";

const STATE_KEY: Record<UseState, string> = {
  set: "SETTINGS_TAB.SET",
  "not-set": "SETTINGS_TAB.NOT_SET",
  "not-added": "SETTINGS_TAB.NOT_ADDED_SHORT",
  loading: "SETTINGS_TAB.LOADING",
};

const StateMark = ({ state }: Readonly<{ state: UseState }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (state === "loading") return <span className="se-hint">…</span>;
  if (state === "set") {
    return (
      <span className="se-row se-ok">
        <Check size={13} aria-hidden />
        <span>{t(STATE_KEY.set)}</span>
      </span>
    );
  }
  const Icon = state === "not-added" ? CircleX : AlertTriangle;
  return (
    <span className={`se-row se-label ${state === "not-added" ? "se-err" : "se-warn"}`}>
      <Icon size={13} aria-hidden />
      <span>{t(STATE_KEY[state])}</span>
    </span>
  );
};

/** Set, Not set, or "loading" while the answer is not known (null). */
const stateOf = (isSet: boolean | null): UseState => {
  if (isSet === null) return "loading";
  return isSet ? "set" : "not-set";
};

const packageState = (loading: boolean, added: boolean): UseState => {
  if (loading) return "loading";
  return added ? "set" : "not-added";
};

interface IUseGroupProps {
  title: string;
  empty: string;
  items: Array<{ name: string; state: UseState; from?: string }>;
}

const UseGroup = ({ title, empty, items }: Readonly<IUseGroupProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <section className="se-field" aria-label={title}>
      <h3 className="se-label">{title}</h3>
      {items.length === 0 && <span className="se-hint">{empty}</span>}
      {items.map((item) => (
        <div key={item.name} className="se-uses-row max-w-xl">
          <code className="se-mono flex-1 truncate">{item.name}</code>
          {item.from && <span className="se-hint se-mono">{t("SETTINGS_TAB.READ_BY_FILE", { file: item.from })}</span>}
          <StateMark state={item.state} />
        </div>
      ))}
    </section>
  );
};

const PROBLEM_KEY: Record<NotificationProblem, string> = {
  unknown: "SETTINGS_TAB.NOTIFY_UNKNOWN",
  "built-in": "SETTINGS_TAB.NOTIFY_BUILT_IN",
  disabled: "SETTINGS_TAB.NOTIFY_DISABLED",
};

/** "Sends notifications": the configurations the code names in `ctx.notify`, each Ready / Not found / Built-in / Turned off. */
const NotificationGroup = ({ names }: Readonly<{ names: readonly string[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const { data: configs, isLoading, isError } = useNotificationConfigs({ enabled: names.length > 0 });
  const title = t("SETTINGS_TAB.USES_NOTIFICATIONS");
  return (
    <section className="se-field" aria-label={title}>
      <h3 className="se-label">{title}</h3>
      {names.length === 0 && <span className="se-hint">{t("SETTINGS_TAB.USES_NO_NOTIFICATIONS")}</span>}
      {names.map((name) => {
        const problem = configs ? notificationProblem(name, configs) : null;
        let mark = <span className="se-hint">…</span>;
        if (isError) mark = <span className="se-hint">{t("SETTINGS_TAB.NOTIFY_STATUS_FAILED")}</span>;
        else if (problem) {
          mark = (
            <span className={`se-row se-label ${problem === "disabled" ? "se-warn" : "se-err"}`}>
              {problem === "disabled" ? <AlertTriangle size={13} aria-hidden /> : <CircleX size={13} aria-hidden />}
              <span>{t(PROBLEM_KEY[problem])}</span>
            </span>
          );
        } else if (!isLoading && configs) {
          mark = (
            <span className="se-row se-ok">
              <Check size={13} aria-hidden />
              <span>{t("SETTINGS_TAB.NOTIFY_READY")}</span>
            </span>
          );
        }
        return (
          <div key={name} className="se-uses-row max-w-xl">
            <code className="se-mono flex-1 truncate">{name}</code>
            {mark}
          </div>
        );
      })}
      {names.length > 0 && (
        <Link to={scoped(OS_NOTIFICATION_PATH)} className="se-link se-row w-fit">
          {t("SETTINGS_TAB.OPEN_NOTIFICATIONS")}
        </Link>
      )}
    </section>
  );
};

/**
 * One function's "Uses" page (read only): the config values, secrets and packages its code reads, each Set / Not set /
 * Not added. The values are edited in Project · Config & secrets, its logs open in the bottom Logs panel.
 */
export const UsesSection = ({ functionId }: Readonly<{ functionId: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const go = useSettingsNav((state) => state.go);
  const project = useProjectConfig();
  const { packages, isLoading: packagesLoading } = usePackageList();
  const uses = project.byFunction.get(functionId);

  const config = (uses?.config ?? []).map(({ name, from }) => ({ name, from, state: stateOf(project.configIsSet(name)) }));
  const secrets = (uses?.secrets ?? []).map(({ name, from }) => ({ name, from, state: stateOf(project.secretIsSet(name)) }));
  const packageItems = (uses?.packages ?? []).map((name) => ({ name, state: packageState(packagesLoading, Object.hasOwn(packages, name)) }));

  return (
    <div className="se-section">
      <h2 className="se-title">{t("SETTINGS_TAB.USES")}</h2>
      <p className="se-subtitle">{t("SETTINGS_TAB.USES_HINT")}</p>
      {project.isError && (
        <span className="se-err" role="alert">
          {t("SETTINGS_TAB.STATUS_FAILED")}
        </span>
      )}
      <UseGroup title={t("SETTINGS_TAB.USES_CONFIG")} empty={t("SETTINGS_TAB.USES_NO_CONFIG")} items={config} />
      <UseGroup title={t("SETTINGS_TAB.USES_SECRETS")} empty={t("SETTINGS_TAB.USES_NO_SECRETS")} items={secrets} />
      <UseGroup title={t("SETTINGS_TAB.USES_PACKAGES")} empty={t("SETTINGS_TAB.USES_NO_PACKAGES")} items={packageItems} />
      <NotificationGroup names={uses?.notifications ?? []} />
      <p className="se-hint">{t("SETTINGS_TAB.RUNTIME_NAMES")}</p>
      <div className="se-row flex-wrap">
        <button type="button" className="se-btn" data-variant="secondary" onClick={() => go(HOME_PAGE)}>
          {t("SETTINGS_TAB.EDIT_IN_PROJECT")}
        </button>
        <button type="button" className="se-btn" data-variant="secondary" onClick={() => showLogs(functionId)}>
          {t("SETTINGS_TAB.SHOW_FUNCTION_LOGS", { name: functionId })}
        </button>
      </div>
    </div>
  );
};
