import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { rememberDeepLink } from "@/lib/deep-link";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { LayoutGrid } from "lucide-react";
import { useState } from "react";
import { useNavigate, useParams } from "react-router";
import { areaHomePath, areaHomeRelative, LAUNCHER_APPS, type LauncherApp } from "./launcher";

const MODULE = "os.shared";

/**
 * The app launcher of the shell, shown in every area. Its tiles are the five areas, which are one app now:
 * they navigate inside it, to the area's home in the current environment. With none selected they go to the
 * project list and remember the area, so opening a project lands there (the deep-link redirect on the
 * environment dashboard applies it). The other Blocks apps stay in genesis's own switcher in the header.
 *
 * It sits in the bottom-right corner: the header is genesis's, with no slot, and its right-hand controls
 * (including genesis's switcher) must stay uncovered.
 */
export function AppLauncher() {
  const { t } = useT(MODULE);
  const navigate = useNavigate();
  const { itemId } = useParams();
  const { selectedProject } = useProjectStore();
  const [open, setOpen] = useState(false);

  const environmentId = itemId ?? selectedProject?.itemId;

  const onSelect = (app: LauncherApp) => {
    setOpen(false);
    if (!environmentId && app.key !== "os") rememberDeepLink(areaHomeRelative(app.key));
    navigate(areaHomePath(app.key, environmentId));
  };

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <button
          type="button"
          aria-label={t("APP_LAUNCHER.SELISE_BLOCKS_APPS")}
          className={cn(
            "fixed bottom-4 right-4 z-40 flex h-10 w-10 items-center justify-center rounded-full border bg-background text-muted-foreground shadow-md transition-colors",
            "hover:bg-accent hover:text-foreground focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring",
            open && "bg-accent text-foreground",
          )}
        >
          <LayoutGrid className="h-5 w-5" />
        </button>
      </PopoverTrigger>
      <PopoverContent align="end" side="top" sideOffset={8} className="w-[280px] rounded-2xl p-3 shadow-xl">
        <p className="mb-2 px-1 text-[13px] font-semibold text-foreground">
          {t("APP_LAUNCHER.SELISE_BLOCKS_APPS")}
        </p>
        <div className="grid grid-cols-3">
          {LAUNCHER_APPS.map((app) => {
            const label = app.label ?? t(app.labelKey ?? app.key);
            return (
              <button
                key={app.key}
                type="button"
                onClick={() => onSelect(app)}
                className="flex flex-col items-center gap-2 rounded-xl p-3 text-center transition-colors hover:bg-accent focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
              >
                <span
                  aria-hidden="true"
                  className="flex h-10 w-10 items-center justify-center rounded-[10px] text-base font-semibold text-white"
                  style={{ backgroundColor: app.accent }}
                >
                  {label.charAt(0).toUpperCase()}
                </span>
                <span className="line-clamp-1 max-w-[80px] text-[12px] font-medium leading-tight text-foreground">
                  {label}
                </span>
              </button>
            );
          })}
        </div>
      </PopoverContent>
    </Popover>
  );
}
