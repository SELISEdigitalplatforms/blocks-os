import { memo } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IAppLogLine } from "@/modules/logic/function-app/types/app-log.types";
import { callOf } from "@/modules/logic/function-app/utils/app-log";
import { isLimitError, openLimitsPage } from "@/modules/logic/function-app/utils/limits";
import { formatTimeOfDay } from "@/modules/logic/lib/format";

/** Text of a call line: `GET /api/fn/hello 200 12 ms`. */
export const callText = (line: IAppLogLine): string => {
  const call = callOf(line);
  return call ? `${call.method} ${call.path} ${call.status} ${call.durationMs} ms` : line.message;
};

/** One line of the app log: time, level, function, message. A call line opens its run when clicked. */
export const AppLogRow = memo(({ line, onOpenRun }: Readonly<{ line: IAppLogLine; onOpenRun: (requestId: string) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const call = callOf(line);
  const { requestId } = line;
  return (
    <div className="wal-row" data-kind={line.kind} data-level={line.level} data-muted={line.muted ? "true" : undefined}>
      <span className="wal-time">{formatTimeOfDay(line.at)}</span>
      <span className="wal-level">{line.level}</span>
      <span className="wal-fn" title={line.functionId}>
        {line.functionId || t("APP_LOG.APP")}
      </span>
      <span className="wal-msg">
        {call && requestId ? (
          <button type="button" className="wal-call" title={t("APP_LOG.OPEN_RUN")} onClick={() => onOpenRun(requestId)}>
            {callText(line)}
          </button>
        ) : (
          line.message
        )}
        {call?.coldStart && <span className="wal-cold"> {t("APP_LOG.COLD")}</span>}
        {!call && isLimitError(line.message) && (
          <button type="button" className="wal-call wal-limits" onClick={openLimitsPage}>
            {t("LIMITS.SEE_PAGE")}
          </button>
        )}
      </span>
    </div>
  );
});
AppLogRow.displayName = "AppLogRow";
