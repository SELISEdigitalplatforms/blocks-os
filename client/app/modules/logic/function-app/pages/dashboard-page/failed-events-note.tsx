import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFailedEventCount } from "@/modules/logic/function-app/hooks/use-events";

const REFRESH_MS = 60_000;

/** Link to the Functions page with the EVENTS panel open on Failed (`?panel=events&eventStatus=failed`). */
export const useFailedEventsPath = () => {
  const scoped = useScopedPath();
  return `${scoped(FUNCTION_APP_ROUTES.LIST)}?panel=events&eventStatus=failed`;
};

/** Dashboard note, only while background events failed in the last 7 days; opens the Events tab on Failed. */
export const FailedEventsNote = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const count = useFailedEventCount({ refetchInterval: REFRESH_MS });
  const path = useFailedEventsPath();
  if (count <= 0) return null;
  return (
    <div
      data-testid="failed-events-note"
      className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-warning-200 bg-warning-50 px-4 py-3 text-sm text-warning-800"
    >
      <span>{t("DASHBOARD.FAILED_EVENTS", { count })}</span>
      <Link to={path} className="font-medium underline">
        {t("DASHBOARD.OPEN_EVENTS")}
      </Link>
    </div>
  );
};
