import { useState } from "react";
import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FileCode2, Folder, Plus } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { changeCount, fileLabel, fileTree, markOf, type ChangeMark as Mark } from "@/modules/logic/function-app/utils/workspace";

const LEGEND: { mark: Mark; key: string }[] = [
  { mark: "A", key: "FILES.LEGEND_ADDED" },
  { mark: "M", key: "FILES.LEGEND_CHANGED" },
  { mark: "D", key: "FILES.LEGEND_DELETED" },
  { mark: "C", key: "FILES.LEGEND_CONFLICT" },
];

interface IFileTreeProps {
  workspace: IWorkingCopy;
  selected: string | null;
  onSelect: (path: string) => void;
  onNewFile: () => void;
  onDiscardAll: () => void;
}

/** The Files tab's left card: every file of the workspace by folder, with its uncommitted mark. */
export const FileTree = ({ workspace, selected, onSelect, onNewFile, onDiscardAll }: IFileTreeProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const [filter, setFilter] = useState("");
  const groups = fileTree(workspace, filter);
  const changes = changeCount(workspace);

  return (
    <Card className="flex min-w-0 flex-col overflow-hidden">
      <div className="flex items-center justify-between gap-2 border-b px-4 py-3">
        <span className="text-sm font-semibold">{t("FILES.FILES")}</span>
        <Button size="sm" variant="outline" className="h-8 gap-1.5" onClick={onNewFile}>
          <Plus className="h-3.5 w-3.5" />
          {t("FILES.NEW_FILE")}
        </Button>
      </div>
      <div className="px-3 pt-3">
        <Input
          className="h-8"
          placeholder={t("FILES.FILTER")}
          aria-label={t("FILES.FILTER")}
          value={filter}
          onChange={(event) => setFilter(event.target.value)}
        />
      </div>
      <nav className="flex min-h-0 flex-1 flex-col overflow-y-auto px-2 py-2 text-sm" aria-label={t("FILES.FILES")}>
        {groups.length === 0 && <p className="px-2 py-6 text-center text-xs text-medium-emphasis">{t("FILES.NO_FILES")}</p>}
        {groups.map((group) => (
          <div key={group.folder || "root"} className="flex flex-col">
            {group.folder && (
              <div className="flex items-center gap-2 px-2 py-1.5 text-medium-emphasis">
                <Folder className="h-3.5 w-3.5" />
                <span className="truncate font-mono text-xs">{group.folder}</span>
              </div>
            )}
            {group.files.map((file) => {
              const mark = markOf(file, workspace.conflicts);
              return (
                <button
                  key={file.path}
                  type="button"
                  aria-current={selected === file.path ? "true" : undefined}
                  className={cn(
                    "flex items-center gap-2 rounded-sm py-1.5 pr-2 text-left hover:bg-muted/60",
                    group.folder ? "pl-6" : "pl-2",
                    selected === file.path && "bg-primary/10 text-primary",
                    file.status === "deleted" && "text-low-emphasis line-through",
                  )}
                  onClick={() => onSelect(file.path)}
                >
                  <FileCode2 className="h-3.5 w-3.5 shrink-0 text-low-emphasis" />
                  <span className="min-w-0 flex-1 truncate font-mono text-xs">{fileLabel(file.path)}</span>
                  {mark && <ChangeMark mark={mark} />}
                </button>
              );
            })}
          </div>
        ))}
      </nav>
      <div className="flex flex-col gap-2 border-t px-4 py-3 text-xs text-medium-emphasis">
        <div className="flex flex-wrap items-center gap-2">
          {LEGEND.map((item) => (
            <span key={item.mark} className="flex items-center gap-1">
              <ChangeMark mark={item.mark} />
              <span>{t(item.key)}</span>
            </span>
          ))}
        </div>
        <Link to={scoped(FUNCTION_APP_ROUTES.MIDDLEWARE_LIST)} className="text-xs font-semibold text-primary hover:underline">
          {t("FILES.ALL_MIDDLEWARE")}
        </Link>
        {changes > 0 && (
          <div className="flex flex-wrap items-center gap-1">
            <span>{t("FILES.CHANGES_SINCE", { count: changes })}</span>
            <code className="font-mono font-semibold text-primary">{shortId(workspace.baseCommitId) || "—"}</code>
            <span>·</span>
            <button type="button" className="font-semibold text-primary hover:underline" onClick={onDiscardAll}>
              {t("FILES.DISCARD_ALL")}
            </button>
          </div>
        )}
      </div>
    </Card>
  );
};
