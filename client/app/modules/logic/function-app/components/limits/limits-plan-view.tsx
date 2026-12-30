import type { ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { formatUiNumber } from "@/lib/ui-locale";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useSavedRequests } from "@/modules/logic/function-app/hooks/use-saved-requests";
import type { IProjectLimits, IProjectStorage } from "@/modules/logic/function-app/types/limits.types";
import { formatBytes, formatMegabytes, storageLevel, storagePercent } from "@/modules/logic/function-app/utils/limits";
import { formatRelativeTime } from "@/modules/logic/lib/format";

type Translate = ReturnType<typeof useT>["t"];

interface IRow {
  label: string;
  value: ReactNode;
}

const Block = ({ title, rows, children }: Readonly<{ title: string; rows: IRow[]; children?: ReactNode }>) => (
  <section className="se-card" aria-label={title}>
    <h3 className="se-label">{title}</h3>
    {children}
    <dl className="se-limits">
      {rows.map((row) => (
        <div key={row.label} className="se-limits-row">
          <dt className="se-hint">{row.label}</dt>
          <dd>{row.value}</dd>
        </div>
      ))}
    </dl>
  </section>
);

const LEVEL_CLASS: Record<string, string> = { warn: "se-warn", over: "se-err" };

/** The storage bar: share used, yellow from 80 %, red at or above the quota; "not measured yet" before the first check. */
const StorageMeter = ({ storage, t }: Readonly<{ storage: IProjectStorage; t: Translate }>) => {
  const percent = storagePercent(storage);
  const level = storageLevel(storage);
  if (percent === null || storage.usedMb === null) return <p className="se-hint">{t("LIMITS.STORAGE_NOT_MEASURED")}</p>;
  return (
    <div className="se-field" data-testid="storage-meter" data-level={level}>
      <div className="se-meter" data-level={level} aria-hidden>
        <span style={{ width: `${percent}%` }} />
      </div>
      <span className={LEVEL_CLASS[level] ?? ""}>
        {t("LIMITS.STORAGE_USED", { used: formatMegabytes(storage.usedMb), quota: formatMegabytes(storage.quotaMb), percent: formatUiNumber(percent) })}
      </span>
      {level === "warn" && <span className="se-warn">{t("LIMITS.STORAGE_WARN")}</span>}
      {level === "over" && (
        <span className="se-err" role="alert">
          {t("LIMITS.STORAGE_OVER")}
        </span>
      )}
      {storage.checkedAt && <span className="se-hint">{t("LIMITS.STORAGE_CHECKED", { when: formatRelativeTime(storage.checkedAt) })}</span>}
    </div>
  );
};

const instancesText = (limits: IProjectLimits, t: Translate) =>
  limits.instances.min === limits.instances.max
    ? formatUiNumber(limits.instances.max)
    : t("LIMITS.RANGE", { min: formatUiNumber(limits.instances.min), max: formatUiNumber(limits.instances.max) });

const savedText = (count: number | undefined, max: number | undefined, t: Translate) => {
  if (count === undefined) return t("LIMITS.UNKNOWN");
  return max === undefined ? formatUiNumber(count) : t("LIMITS.OF", { count: formatUiNumber(count), max: formatUiNumber(max) });
};

/** The collection cap and call rate, when the service sends them. */
const optionalDbRows = (database: IProjectLimits["database"], t: Translate): IRow[] => {
  const rows: IRow[] = [];
  if (database.maxCollections !== undefined) rows.push({ label: t("LIMITS.DB_COLLECTIONS"), value: formatUiNumber(database.maxCollections) });
  if (database.callsPerSecond !== undefined) {
    const burst = formatUiNumber(database.callsBurst ?? database.callsPerSecond);
    rows.push({ label: t("LIMITS.DB_RATE"), value: t("LIMITS.DB_RATE_VALUE", { rate: formatUiNumber(database.callsPerSecond), burst }) });
  }
  return rows;
};

/** Every limit of the project, read-only, in six groups. The Settings page and the Guide page both show it. */
export const LimitsPlanView = ({ limits }: Readonly<{ limits: IProjectLimits }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const saved = useSavedRequests();
  const { instances, sleep, storage, history, calls, database, notify } = limits;
  const n = (value: number) => formatUiNumber(value);

  return (
    <>
      <Block
        title={t("LIMITS.INSTANCES")}
        rows={[
          { label: t("LIMITS.INSTANCE_SIZE"), value: t("LIMITS.INSTANCE_SIZE_VALUE", { cores: n(instances.cpuCores), memory: formatMegabytes(instances.memoryMb) }) },
          { label: t("LIMITS.INSTANCE_COUNT"), value: instancesText(limits, t) },
          { label: t("LIMITS.SLEEP"), value: sleep.enabled ? t("LIMITS.SLEEP_ON", { minutes: n(sleep.idleMinutes) }) : t("LIMITS.SLEEP_OFF") },
        ]}
      >
        {sleep.enabled && <p className="se-hint">{t("LIMITS.SLEEP_HINT")}</p>}
      </Block>
      <Block title={t("LIMITS.STORAGE")} rows={storage ? [{ label: t("LIMITS.STORAGE_QUOTA"), value: formatMegabytes(storage.quotaMb) }] : []}>
        {storage ? <StorageMeter storage={storage} t={t} /> : <p className="se-hint">{t("LIMITS.STORAGE_NONE")}</p>}
      </Block>
      <Block
        title={t("LIMITS.HISTORY")}
        rows={[
          { label: t("LIMITS.RUNS_KEPT"), value: t("LIMITS.DAYS", { count: history.runDays }) },
          { label: t("LIMITS.DAILY_KEPT"), value: t("LIMITS.DAYS", { count: history.dailySummaryDays }) },
          { label: t("LIMITS.DEPLOYS_KEPT"), value: t("LIMITS.DEPLOYS_KEPT_VALUE", { count: history.deployReportsKept }) },
          ...(history.buildsPerHour ? [{ label: t("LIMITS.BUILDS_PER_HOUR"), value: n(history.buildsPerHour) }] : []),
          { label: t("LIMITS.SAVED_REQUESTS"), value: savedText(saved.data?.requests.length, saved.data?.maxRequests, t) },
        ]}
      >
        <p className="se-hint">{t("LIMITS.RUNS_HINT")}</p>
      </Block>
      <Block
        title={t("LIMITS.CALLS")}
        rows={[
          { label: t("LIMITS.HTTP_TIMEOUT"), value: t("LIMITS.SECONDS", { count: calls.httpTimeoutSeconds }) },
          { label: t("LIMITS.BACKGROUND_TIMEOUT"), value: t("LIMITS.MINUTES", { count: calls.backgroundTimeoutMinutes }) },
          { label: t("LIMITS.BODY"), value: t("LIMITS.BODY_VALUE", { size: formatBytes(calls.defaultBodyBytes), max: formatBytes(calls.maxBodyBytes) }) },
        ]}
      >
        <p className="se-hint">{t("LIMITS.BACKGROUND_HINT")}</p>
      </Block>
      <Block
        title={t("LIMITS.DATABASE")}
        rows={[
          { label: t("LIMITS.DB_QUERY_TIME"), value: t("LIMITS.SECONDS", { count: database.queryTimeoutMs / 1000 }) },
          { label: t("LIMITS.DB_FIND"), value: t("LIMITS.DB_FIND_VALUE", { count: n(database.maxFindLimit) }) },
          { label: t("LIMITS.DB_INDEXES"), value: t("LIMITS.DB_INDEXES_VALUE", { count: n(database.maxIndexesPerCollection) }) },
          ...optionalDbRows(database, t),
          { label: t("LIMITS.DB_SIZE"), value: t("LIMITS.DB_SIZE_VALUE", { call: formatBytes(database.maxCallBytes), answer: formatBytes(database.maxAnswerBytes) }) },
        ]}
      />
      <Block title={t("LIMITS.NOTIFICATIONS")} rows={[{ label: t("LIMITS.NOTIFY_PAYLOAD"), value: formatBytes(notify.maxPayloadBytes) }]} />
    </>
  );
};
