import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { showErrorToast } from "@/hooks/use-toast";
import { getRuntimeEnv } from "@/lib/runtime-env";
import { cn } from "@/lib/utils";
import { tStatic, useT } from "@seliseblocks/genesis-os/i18n";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { LayoutGrid } from "lucide-react";
import { useState } from "react";
import { useNavigate, useParams } from "react-router";
import {
  areaHomePath,
  buildInitiateUrl,
  isFollowableUrl,
  LAUNCHER_APPS,
  type LauncherApp,
} from "./launcher";

const MODULE = "data.shared";

const defaultNavigateExternal = (url: string) => window.location.assign(url);

const labelOf = (app: LauncherApp) =>
  app.label ?? (app.labelKey ? tStatic(MODULE, app.labelKey) : app.key);

/**
 * The app launcher of the shell, shown in every area. The five area tiles (os, data, logic, localization,
 * monitor) are one app now, so they navigate inside it with no IAM call: to the area's home in the current
 * environment, or to the project list when none is selected. The other tiles ask IAM for an authorization URL
 * with their own client id and callback (`/api/idp/initiate`) and leave, as the old launcher did.
 */
export function AppLauncher({
  navigateExternal = defaultNavigateExternal,
}: {
  navigateExternal?: (url: string) => void;
}) {
  const { t } = useT(MODULE);
  const navigate = useNavigate();
  const { itemId } = useParams();
  const { selectedProject } = useProjectStore();
  const [open, setOpen] = useState(false);
  const [loadingKey, setLoadingKey] = useState<string | null>(null);

  const environmentId = itemId ?? selectedProject?.itemId;

  const initiateLogin = async (app: Extract<LauncherApp, { kind: "external" }>) => {
    if (loadingKey) return;
    setLoadingKey(app.key);
    try {
      const blocksKey = getRuntimeEnv("BLOCKS_X_BLOCKS_KEY");
      const clientId = getRuntimeEnv(app.clientIdKey) || app.fallbackClientId;
      const url = buildInitiateUrl(
        getRuntimeEnv("BLOCKS_IAM_BASE_URL"),
        blocksKey,
        clientId,
        getRuntimeEnv(app.callbackKey),
      );
      const headers: Record<string, string> = {};
      if (blocksKey) headers["X-Blocks-Key"] = blocksKey;
      const response = await fetch(url, { headers });
      const data = (await response.json()) as { redirect_uri?: unknown };
      if (isFollowableUrl(data.redirect_uri)) {
        navigateExternal(data.redirect_uri);
        return;
      }
      showErrorToast({ errors: t("BLOCKS_APP_LAUNCHER.FAILED_TO_GET_AUTHORIZATION_URL") });
    } catch {
      showErrorToast({ errors: t("BLOCKS_APP_LAUNCHER.UNABLE_TO_OPEN_APP_PLEASE_TRY") });
    }
    setLoadingKey(null);
  };

  const onSelect = (app: LauncherApp) => {
    if (app.kind === "area") {
      setOpen(false);
      navigate(areaHomePath(app.key, environmentId));
      return;
    }
    void initiateLogin(app);
  };

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <button
          type="button"
          aria-label={t("BLOCKS_APP_LAUNCHER.SELISE_BLOCKS_APPS")}
          className={cn(
            "fixed right-4 top-3 z-50 flex h-9 w-9 items-center justify-center rounded-full border bg-background text-muted-foreground shadow-sm transition-colors",
            "hover:bg-accent hover:text-foreground focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring",
            open && "bg-accent text-foreground",
          )}
        >
          <LayoutGrid className="h-5 w-5" />
        </button>
      </PopoverTrigger>
      <PopoverContent align="end" sideOffset={8} className="w-[280px] rounded-2xl p-3 shadow-xl">
        <p className="mb-2 px-1 text-[13px] font-semibold text-foreground">
          {t("BLOCKS_APP_LAUNCHER.SELISE_BLOCKS_APPS")}
        </p>
        <div className="grid grid-cols-3">
          {LAUNCHER_APPS.map((app) => (
            <button
              key={app.key}
              type="button"
              onClick={() => onSelect(app)}
              disabled={loadingKey !== null}
              className="flex flex-col items-center gap-2 rounded-xl p-3 text-center transition-colors hover:bg-accent focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring disabled:opacity-50"
            >
              <span
                aria-hidden="true"
                className="flex h-10 w-10 items-center justify-center rounded-[10px] text-base font-semibold text-white"
                style={{ backgroundColor: app.accent }}
              >
                {labelOf(app).charAt(0).toUpperCase()}
              </span>
              <span className="line-clamp-1 max-w-[80px] text-[12px] font-medium leading-tight text-foreground">
                {loadingKey === app.key ? t("BLOCKS_APP_LAUNCHER.OPENING") : labelOf(app)}
              </span>
            </button>
          ))}
        </div>
      </PopoverContent>
    </Popover>
  );
}
