import { useT } from "@seliseblocks/genesis-os";
import { RefreshCw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { formatTimeOfDay } from "@/modules/logic/lib/format";

export interface IRefreshStatusProps {
  /** Newest time any dashboard number was read (ms); null before the first answer. */
  updatedAt: number | null;
  refreshing: boolean;
  onRefresh: () => void;
}

/** "Updated 10:42:13" and a Refresh button; the numbers also read again by themselves while the tab is open. */
export const RefreshStatus = ({ updatedAt, refreshing, onRefresh }: Readonly<IRefreshStatusProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const time = updatedAt ? formatTimeOfDay(new Date(updatedAt).toISOString()).slice(0, 8) : null;
  return (
    <div className="flex items-center gap-2">
      <span className="text-xs text-medium-emphasis" data-testid="dashboard-updated">
        {time ? t("DASHBOARD.UPDATED_AT", { time }) : t("DASHBOARD.UPDATED_NEVER")}
      </span>
      <Button variant="outline" size="sm" className="gap-1.5" onClick={onRefresh} disabled={refreshing} title={t("DASHBOARD.REFRESH_HINT")}>
        <RefreshCw className={cn("h-3.5 w-3.5", refreshing && "animate-spin")} aria-hidden="true" />
        <span>{t("DASHBOARD.REFRESH")}</span>
      </Button>
    </div>
  );
};
