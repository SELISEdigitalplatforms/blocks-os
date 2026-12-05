import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useLiveLogs, type LiveLogsStatus } from "@/modules/logic/function-app/hooks/use-live-logs";
import { formatTimeOfDay } from "@/modules/logic/functions/utils/format";
import "@/modules/logic/function-app/components/runs-panel/features.css";

const STATUS_KEY: Readonly<Record<LiveLogsStatus, string>> = {
  off: "LIVE_LOGS.STATUS_OFF",
  connecting: "LIVE_LOGS.STATUS_CONNECTING",
  live: "LIVE_LOGS.STATUS_LIVE",
  reconnecting: "LIVE_LOGS.STATUS_RECONNECTING",
  stopped: "LIVE_LOGS.STATUS_STOPPED",
};

/** Why the stream stopped, by the HTTP status the service answered. */
const STOPPED_KEY: Readonly<Record<number, string>> = {
  401: "LIVE_LOGS.STOPPED_401",
  403: "LIVE_LOGS.STOPPED_403",
  404: "LIVE_LOGS.STOPPED_404",
  429: "LIVE_LOGS.STOPPED_429",
};

/** Live log lines of one function, streamed only while the toggle is on (off by default; nothing is stored). */
export const LiveLogsSection = ({ functionId }: Readonly<{ functionId: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [watching, setWatching] = useState(false);
  const { lines, dropped, status, stoppedBy, clear } = useLiveLogs(functionId, watching);

  return (
    <div className="se-section">
      <h2 className="se-title">{t("LIVE_LOGS.TITLE")}</h2>
      <p className="se-subtitle">{t("LIVE_LOGS.NOTE")}</p>
      <div className="se-row">
        <button type="button" className="se-btn" aria-pressed={watching} onClick={() => setWatching((current) => !current)}>
          {watching ? t("LIVE_LOGS.STOP") : t("LIVE_LOGS.START")}
        </button>
        <button type="button" className="se-btn" data-variant="secondary" disabled={lines.length === 0 && dropped === 0} onClick={clear}>
          {t("LIVE_LOGS.CLEAR")}
        </button>
        <span className="se-hint">{t(STATUS_KEY[status])}</span>
      </div>
      {stoppedBy !== null && (
        <p className="se-hint" role="alert">
          {t(STOPPED_KEY[stoppedBy] ?? "LIVE_LOGS.STOPPED_404")}
        </p>
      )}
      {dropped > 0 && <p className="se-hint">{t("LIVE_LOGS.DROPPED", { count: dropped })}</p>}
      {lines.length === 0 ? (
        <p className="se-hint">{t(watching ? "LIVE_LOGS.WAITING" : "LIVE_LOGS.EMPTY")}</p>
      ) : (
        <div className="wbx-lines" aria-label={t("LIVE_LOGS.TITLE")}>
          {lines.map((line) => (
            <div key={line.id} className="wbx-line" data-level={line.level}>
              <span className="wbx-line-time">{formatTimeOfDay(line.at)}</span>
              <span className="wbx-line-time">{line.level}</span>
              <span className="wbx-line-time">{line.podName}</span>
              <span>{line.message}</span>
            </div>
          ))}
        </div>
      )}
    </div>
  );
};
