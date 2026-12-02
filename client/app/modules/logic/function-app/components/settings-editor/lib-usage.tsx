import { useMemo, useState } from "react";
import { X } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE, WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { importersOf } from "@/modules/logic/function-app/components/settings-editor/model/code-reads";
import { openFile } from "@/modules/logic/function-app/components/workbench/extensions";
import { useWorkspaceSnapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import "@/modules/logic/function-app/components/settings-editor/settings-editor.css";

const fileName = (path: string) => path.split("/").at(-1) ?? path;
const folderOf = (path: string) => path.slice(0, path.lastIndexOf("/"));

/**
 * "Used by N files" above a lib file, and the peek list of the files that import it: a change here goes live for all
 * of them on the next deploy. Renders nothing for other files or a lib file no one imports.
 */
export const LibUsage = ({ path }: Readonly<{ path: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { snapshot } = useWorkspaceSnapshot();
  const [open, setOpen] = useState(false);
  const importers = useMemo(() => (path.startsWith(WORKSPACE_PATHS.LIB) ? importersOf(path, snapshot) : []), [path, snapshot]);
  if (importers.length === 0) return null;
  const label = t("SETTINGS_TAB.USED_BY", { count: importers.length });

  return (
    <div>
      <div className="se-lens">
        <button type="button" className="se-link" aria-expanded={open} onClick={() => setOpen((value) => !value)}>
          {label}
        </button>
      </div>
      {open && (
        <div className="se-peek">
          <div className="se-peek-head">
            <strong className="se-mono">{fileName(path)}</strong>
            <span className="se-hint flex-1">
              {label} · {t("SETTINGS_TAB.GOES_LIVE_FOR_ALL")}
            </span>
            <button type="button" className="se-icon-btn" aria-label={t("WORKBENCH.CLOSE")} onClick={() => setOpen(false)}>
              <X size={13} aria-hidden />
            </button>
          </div>
          {importers.map((item) => (
            <button key={item.path} type="button" className="se-peek-item" onClick={() => openFile(item.path)}>
              <span className="se-mono">{fileName(item.path)}</span>
              <span className="se-hint flex-1">{folderOf(item.path)}</span>
              <span className="se-hint">{t("SETTINGS_TAB.LINE", { line: item.line })}</span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
};
