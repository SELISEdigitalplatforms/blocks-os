import { useT } from "@seliseblocks/genesis-os/i18n";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { FALLBACK_MODULE } from "../i18n/fallback";

/**
 * Stands in for a data page while its chunk loads (the route's HydrateFallback), so a deep link to
 * `/app/:itemId/data-gateway/...` or `/app/:itemId/storage/...` shows the shell with a placeholder instead of a blank
 * page. Its text is in the small `data.fallback` namespace: the page namespaces load with the pages.
 */
export function DataPageFallback() {
  const { t } = useT(FALLBACK_MODULE);
  const loading = t("PAGE_FALLBACK.LOADING");

  return (
    <div role="status" aria-live="polite" aria-label={loading} className="flex w-full flex-col gap-4 p-4">
      <Skeleton className="h-8 w-1/3" />
      <Skeleton className="h-4 w-2/3" />
      <Skeleton className="h-64 w-full" />
      <span className="sr-only">{loading}</span>
    </div>
  );
}
