import { useEffect } from "react";
import { useRouteError } from "react-router";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { AlertTriangle, RotateCcw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { EmptyState } from "@/components/ui-kits/empty-state";
import { SHARED_MODULE } from "@/modules/logic/i18n/shared";
import { claimChunkReload, isChunkLoadError } from "@/modules/logic/lib/route-error";

/**
 * The error page of the logic routes: a page chunk that fails to load (stale after a deploy) or a page that throws shows a
 * short message with Reload, inside the console shell. A chunk error reloads the page once by itself (guarded against loops).
 */
export function LogicRouteError() {
  const { t } = useT(SHARED_MODULE);
  const error = useRouteError();
  const chunkFailed = isChunkLoadError(error);

  useEffect(() => {
    console.error("Logic page failed", error);
    if (chunkFailed && claimChunkReload()) globalThis.location.reload();
  }, [error, chunkFailed]);

  return (
    <EmptyState
      icon={AlertTriangle}
      title={t("ROUTE_ERROR.TITLE")}
      description={t(chunkFailed ? "ROUTE_ERROR.UPDATED_TEXT" : "ROUTE_ERROR.TEXT")}
      descriptionRole="alert"
      action={
        <Button variant="outline" className="gap-1.5" onClick={() => globalThis.location.reload()}>
          <RotateCcw className="h-4 w-4" />
          <span>{t("ROUTE_ERROR.RELOAD")}</span>
        </Button>
      }
    />
  );
}
