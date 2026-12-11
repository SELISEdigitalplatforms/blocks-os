import { Database } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
import { LimitsLink } from "@/modules/logic/function-app/components/limits/limits-link";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useProjectLimits } from "@/modules/logic/function-app/hooks/use-project-limits";
import { formatMegabytes, openLimitsPage, storageLevel } from "@/modules/logic/function-app/utils/limits";

/** Dashboard banner while the ctx.db storage is at 80 % or more (red when over), with a link to "Limits & plan". */
export const StorageBanner = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const storage = useProjectLimits().data?.storage;
  const level = storageLevel(storage);
  if (!storage || (level !== "warn" && level !== "over")) return null;
  const over = level === "over";
  return (
    <div
      role={over ? "alert" : undefined}
      data-testid="storage-banner"
      className={cn(
        "flex flex-wrap items-center justify-between gap-2 rounded-md border px-4 py-3 text-sm",
        over ? "border-red-200 bg-red-50 text-red-800" : "border-warning-200 bg-warning-50 text-warning-800",
      )}
    >
      <span>{t(over ? "LIMITS.BANNER_OVER" : "LIMITS.BANNER_WARN", { used: formatMegabytes(storage.usedMb ?? 0), quota: formatMegabytes(storage.quotaMb) })}</span>
      <LimitsLink />
    </div>
  );
};

/** Status bar item, only while the storage is at 80 % or more; opens "Limits & plan". */
export const StorageStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const storage = useProjectLimits().data?.storage;
  const level = storageLevel(storage);
  if (!storage || (level !== "warn" && level !== "over")) return null;
  return (
    <button
      type="button"
      className="wb-status-item"
      data-level={level}
      title={t("LIMITS.TITLE")}
      onClick={openLimitsPage}
      data-testid="storage-status"
    >
      <Database size={12} aria-hidden />
      <span>{t(level === "over" ? "LIMITS.STATUS_OVER" : "LIMITS.STATUS_WARN", { used: formatMegabytes(storage.usedMb ?? 0), quota: formatMegabytes(storage.quotaMb) })}</span>
    </button>
  );
};
