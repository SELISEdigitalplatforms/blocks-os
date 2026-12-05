import { useEffect, type CSSProperties } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { themeCssVars } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import type { ILoadProgress } from "@/modules/logic/function-app/utils/load-progress";

/** Shimmer in the workbench's own colours; no animation when the person asked for less motion. */
const BONE = "bg-[var(--vs-border)] motion-reduce:animate-none";

const ACTIVITY_ICONS = ["files", "search", "git", "runs", "guide"];
/** Widths (%) of the explorer's placeholder rows, indented like a tree. */
const EXPLORER_ROWS = [
  { id: "root", width: 55, indent: 0 },
  { id: "functions", width: 40, indent: 12 },
  { id: "first", width: 62, indent: 24 },
  { id: "second", width: 50, indent: 24 },
  { id: "middleware", width: 45, indent: 12 },
  { id: "lib", width: 35, indent: 12 },
];
const CODE_LINES = [
  { id: "a", width: 38 },
  { id: "b", width: 62 },
  { id: "c", width: 50 },
  { id: "d", width: 24 },
  { id: "e", width: 56 },
];

/** The thin bar at the top of the workbench: the real step the first load is at. Hidden once ready; the text stays for screen readers. */
export const LoadProgress = ({ progress }: Readonly<{ progress: ILoadProgress }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const label = t(progress.labelKey);
  return (
    <>
      {progress.step !== "ready" && (
        <progress
          aria-label={t("WORKBENCH.LOAD_LABEL")}
          aria-valuenow={progress.value}
          aria-valuetext={label}
          max={100}
          value={progress.value}
          className="absolute inset-x-0 top-0 z-10 h-0.5 w-full appearance-none overflow-hidden border-0 bg-transparent transition-all duration-300 motion-reduce:transition-none [&::-moz-progress-bar]:bg-primary [&::-webkit-progress-bar]:bg-transparent [&::-webkit-progress-value]:bg-primary [&::-webkit-progress-value]:transition-all motion-reduce:[&::-webkit-progress-value]:transition-none"
        />
      )}
      <output aria-live="polite" className="sr-only">
        {label}
      </output>
    </>
  );
};

/**
 * The workbench while the file list (and the editor) load: activity bar, explorer rows and an editor area as grey
 * bones in the workbench colours. It only stands in for the workbench; an error or an empty workspace replaces it.
 */
export const WorkbenchSkeleton = ({ className }: Readonly<{ className?: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const userId = useAuthStore((state) => state.user?.sub ?? null);
  const { prefs, load } = useWorkbenchPrefs();
  const { theme } = useWorkbenchTheme();
  useEffect(() => load(userId), [load, userId]);
  const style = { ...themeCssVars(theme), colorScheme: theme.group === "dark" || theme.id === "hcd" ? "dark" : "light" } as CSSProperties;

  return (
    <section className={`wb ${className ?? ""}`} style={style} data-theme={theme.id} aria-label={t("WORKBENCH.LABEL")} aria-busy="true">
      <div className="wb-body" aria-hidden="true">
        <div className="wb-act gap-3 pt-3">
          {ACTIVITY_ICONS.map((id) => (
            <Skeleton key={id} className={`h-6 w-6 ${BONE}`} />
          ))}
        </div>
        {!prefs.sideCollapsed && (
          <div className="wb-side" style={{ width: prefs.sideWidth }}>
            <div className="wb-view-title">
              <Skeleton className={`h-3 w-20 ${BONE}`} />
            </div>
            <div className="flex flex-col gap-2.5 py-2 pr-3">
              {EXPLORER_ROWS.map((row) => (
                <Skeleton key={row.id} className={`h-3.5 ${BONE}`} style={{ width: `${row.width}%`, marginLeft: 12 + row.indent }} />
              ))}
            </div>
          </div>
        )}
        <div className="wb-main">
          <div className="wb-tabs">
            <Skeleton className={`m-2 h-4 w-32 ${BONE}`} />
          </div>
          <div className="flex flex-1 flex-col gap-3 p-6">
            {CODE_LINES.map((line) => (
              <Skeleton key={line.id} className={`h-3 ${BONE}`} style={{ width: `${line.width}%` }} />
            ))}
          </div>
        </div>
      </div>
      <div className="wb-status" aria-hidden="true" />
    </section>
  );
};
