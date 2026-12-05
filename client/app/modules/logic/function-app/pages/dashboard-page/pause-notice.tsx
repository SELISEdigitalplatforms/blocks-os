import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { ITenantPause, PauseReason } from "@/modules/logic/function-app/types/function-app.types";
import { formatAbsoluteTime } from "@/modules/logic/functions/utils/format";

const REASON_KEYS: Record<PauseReason, string> = {
  ipc_violation: "DASHBOARD.PAUSE_REASON_IPC_VIOLATION",
  fetch_blocked_repeat: "DASHBOARD.PAUSE_REASON_FETCH_BLOCKED",
  monitor_forged: "DASHBOARD.PAUSE_REASON_MONITOR_FORGED",
};

/** Who paused the app (and why, when the platform did), with the time. A pause without details (older ones) says only what pause does. */
export const PauseNotice = ({ pause }: Readonly<{ pause: ITenantPause | undefined }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (!pause) return <p>{t("DASHBOARD.PAUSED_BANNER")}</p>;
  const reasonKey = pause.reason ? REASON_KEYS[pause.reason] : undefined;
  let title = t("DASHBOARD.PAUSED_BY_ADMIN");
  if (pause.by === "platform") {
    title = reasonKey ? t("DASHBOARD.PAUSED_AUTO", { reason: t(reasonKey) }) : t("DASHBOARD.PAUSED_AUTO_NO_REASON");
  }
  const at = formatAbsoluteTime(pause.at);
  return (
    <div className="flex flex-col gap-1">
      <p className="font-medium">{at ? t("DASHBOARD.PAUSED_AT", { text: title, time: at }) : title}</p>
      <p>{t("DASHBOARD.PAUSED_BANNER")}</p>
    </div>
  );
};
