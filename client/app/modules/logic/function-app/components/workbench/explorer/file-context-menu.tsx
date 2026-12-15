import { useEffect, useRef } from "react";
import { GitCompare, History } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { SCM_IDS } from "@/modules/logic/function-app/components/scm/scm-open";
import { runCommand, useHasCommand } from "@/modules/logic/function-app/components/workbench/extensions";

export interface IFileMenuAt {
  path: string;
  x: number;
  y: number;
}

/** The Explorer's right-click menu of a file (VS Code look): show its history, compare it with the live version. */
export const FileContextMenu = ({ at, onClose }: Readonly<{ at: IFileMenuAt; onClose: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const ref = useRef<HTMLDivElement>(null);
  const hasHistory = useHasCommand(SCM_IDS.SHOW_FILE_HISTORY);
  const hasCompare = useHasCommand(SCM_IDS.COMPARE_WITH_LIVE);

  useEffect(() => {
    const onDown = (event: MouseEvent) => {
      if (!ref.current?.contains(event.target as Node)) onClose();
    };
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape") onClose();
    };
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onKey);
    ref.current?.querySelector("button")?.focus();
    return () => {
      document.removeEventListener("mousedown", onDown);
      document.removeEventListener("keydown", onKey);
    };
  }, [onClose]);

  const items = [
    hasHistory && { id: SCM_IDS.SHOW_FILE_HISTORY, label: t("WORKBENCH.SHOW_FILE_HISTORY"), icon: History },
    hasCompare && { id: SCM_IDS.COMPARE_WITH_LIVE, label: t("WORKBENCH.COMPARE_WITH_LIVE"), icon: GitCompare },
  ].filter((item) => !!item);
  if (items.length === 0) return null;

  return (
    <div ref={ref} className="wb-menu wb-ctx" role="menu" aria-label={t("WORKBENCH.FILE_ACTIONS", { name: at.path })} style={{ left: at.x, top: at.y }}>
      {items.map(({ id, label, icon: Icon }) => (
        <button
          key={id}
          type="button"
          role="menuitem"
          onClick={() => {
            onClose();
            runCommand(id, at.path);
          }}
        >
          <Icon className="h-3.5 w-3.5" aria-hidden />
          <span>{label}</span>
        </button>
      ))}
    </div>
  );
};
