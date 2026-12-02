import { useState } from "react";
import { Link } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { FileCode2, FilePlus2, Folder, FolderPlus } from "lucide-react";
import { Card } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE, FUNCTION_APP_ROUTES, WORKSPACE_PATHS, shortId } from "@/modules/logic/function-app/constants/function-app.constant";
import { ChangeMark } from "@/modules/logic/function-app/components/change-mark/change-mark";
import type { IWorkingCopy, IWorkspaceFile } from "@/modules/logic/function-app/types/function-app.types";
import { newFilePath, type AddRoot } from "@/modules/logic/function-app/utils/new-file";
import { changeCount, isSettingsFile, markOf, MAX_FOLDER_DEPTH, type ChangeMark as Mark } from "@/modules/logic/function-app/utils/workspace";

const LEGEND: { mark: Mark; key: string }[] = [
  { mark: "A", key: "FILES.LEGEND_ADDED" },
  { mark: "M", key: "FILES.LEGEND_CHANGED" },
  { mark: "D", key: "FILES.LEGEND_DELETED" },
  { mark: "C", key: "FILES.LEGEND_CONFLICT" },
];

const ROOTS: AddRoot[] = ["functions/", "middleware/", "lib/"];
const INDENT = 14;
const TS_EXTENSION = ".ts";

export interface ITreeFolder {
  /** Folder path with a trailing `/`, e.g. `lib/payments/`. */
  path: string;
  name: string;
  folders: ITreeFolder[];
  files: IWorkspaceFile[];
}

/** The tree under one root folder: sub-folders first (by name), then files (by name). */
export const buildFolder = (path: string, files: IWorkspaceFile[]): ITreeFolder => {
  const direct = files.filter((file) => !file.path.slice(path.length).includes("/"));
  const childNames = [...new Set(files.filter((file) => !direct.includes(file)).map((file) => file.path.slice(path.length).split("/")[0]))].sort((a, b) =>
    a.localeCompare(b),
  );
  return {
    path,
    name: path.split("/").at(-2) ?? path,
    folders: childNames.map((name) => buildFolder(`${path}${name}/`, files.filter((file) => file.path.startsWith(`${path}${name}/`)))),
    files: [...direct].sort((a, b) => a.path.localeCompare(b.path)),
  };
};

interface IAdding {
  folder: string;
  mode: "file" | "folder";
}

interface IFileTreeProps {
  workspace: IWorkingCopy;
  selected: string | null;
  onSelect: (path: string) => void;
  onCreate: (path: string) => Promise<boolean>;
  onDiscardAll: () => void;
  /** Starts with the inline name input open in this folder (e.g. "New middleware"). */
  initialAdd?: string | null;
}

const AddInput = ({ adding, workspace, onCreate, onCancel, depth }: { adding: IAdding; workspace: IWorkingCopy; onCreate: (path: string) => Promise<boolean>; onCancel: () => void; depth: number }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [text, setText] = useState("");
  const [busy, setBusy] = useState(false);
  const result = newFilePath(adding.folder, text, workspace, { needsFolder: adding.mode === "folder" });
  const showProblem = text.trim().length > 0 && result.problem !== null;

  const submit = async () => {
    if (!result.path || busy) return;
    setBusy(true);
    const created = await onCreate(result.path);
    setBusy(false);
    if (created) onCancel();
  };

  return (
    <div className="flex flex-col gap-1 py-1 pr-2" style={{ paddingLeft: depth * INDENT + 8 }}>
      <div className="flex items-center gap-1 rounded-sm border border-primary bg-background pr-2">
        <Input
          autoFocus
          aria-label={adding.mode === "folder" ? t("FILES.NEW_FOLDER_NAME") : t("FILES.NEW_FILE_NAME")}
          aria-invalid={showProblem}
          className="h-7 border-0 px-2 font-mono text-xs shadow-none focus-visible:ring-0"
          placeholder={adding.mode === "folder" ? t("FILES.FOLDER_PLACEHOLDER") : t("FILES.FILE_PLACEHOLDER")}
          value={text}
          disabled={busy}
          onChange={(event) => setText(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === "Enter") submit();
            if (event.key === "Escape") onCancel();
          }}
          onBlur={() => !text.trim() && onCancel()}
        />
        <span className="font-mono text-xs text-low-emphasis">{TS_EXTENSION}</span>
      </div>
      {showProblem && result.problem && <p className="text-xs text-error">{t(result.problem, { depth: MAX_FOLDER_DEPTH })}</p>}
      <p className="text-[11px] text-low-emphasis">{t("FILES.ADD_HINT")}</p>
    </div>
  );
};

/** The Files tab's left card: the workspace by folder, like an editor's explorer, with inline "+ file" / "+ folder". */
export const FileTree = ({ workspace, selected, onSelect, onCreate, onDiscardAll, initialAdd = null }: IFileTreeProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const scoped = useScopedPath();
  const [filter, setFilter] = useState("");
  const [adding, setAdding] = useState<IAdding | null>(initialAdd ? { folder: initialAdd, mode: "file" } : null);
  const needle = filter.trim().toLowerCase();
  const visible = workspace.files.filter((file) => !isSettingsFile(file.path) && (!needle || file.path.toLowerCase().includes(needle)));
  const roots = ROOTS.map((root) => buildFolder(root, visible.filter((file) => file.path.startsWith(root))));
  const rootFiles = visible.filter((file) => !ROOTS.some((root) => file.path.startsWith(root))).sort((a, b) => a.path.localeCompare(b.path));
  const changes = changeCount(workspace);

  const fileRow = (file: IWorkspaceFile, depth: number) => {
    const mark = markOf(file, workspace.conflicts);
    return (
      <button
        key={file.path}
        type="button"
        aria-current={selected === file.path ? "true" : undefined}
        className={cn(
          "flex items-center gap-2 rounded-sm py-1.5 pr-2 text-left hover:bg-muted/60",
          selected === file.path && "bg-primary/10 text-primary",
          file.status === "deleted" && "text-low-emphasis line-through",
        )}
        style={{ paddingLeft: depth * INDENT + 8 }}
        onClick={() => onSelect(file.path)}
      >
        <FileCode2 className="h-3.5 w-3.5 shrink-0 text-low-emphasis" />
        <span className="min-w-0 flex-1 truncate font-mono text-xs">{file.path.split("/").at(-1)}</span>
        {file.path === WORKSPACE_PATHS.PACKAGE_JSON && <span className="text-[10px] text-low-emphasis">{t("FILES.READ_ONLY")}</span>}
        {mark && <ChangeMark mark={mark} />}
      </button>
    );
  };

  const folderRows = (folder: ITreeFolder, depth: number): React.ReactNode => {
    const canNest = folder.path.split("/").length - 2 < MAX_FOLDER_DEPTH;
    return (
      <div key={folder.path} className="flex flex-col">
        <div className="group flex items-center gap-2 py-1.5 pr-2 text-medium-emphasis" style={{ paddingLeft: depth * INDENT + 8 }}>
          <Folder className="h-3.5 w-3.5 shrink-0" />
          <span className="min-w-0 flex-1 truncate font-mono text-xs">{`${folder.name}/`}</span>
          <span className="hidden items-center gap-1 group-focus-within:flex group-hover:flex">
            <button type="button" className="rounded-sm p-0.5 hover:bg-muted" aria-label={t("FILES.ADD_FILE_IN", { folder: folder.path })} onClick={() => setAdding({ folder: folder.path, mode: "file" })}>
              <FilePlus2 className="h-3.5 w-3.5" />
            </button>
            {canNest && (
              <button type="button" className="rounded-sm p-0.5 hover:bg-muted" aria-label={t("FILES.ADD_FOLDER_IN", { folder: folder.path })} onClick={() => setAdding({ folder: folder.path, mode: "folder" })}>
                <FolderPlus className="h-3.5 w-3.5" />
              </button>
            )}
          </span>
        </div>
        {adding?.folder === folder.path && <AddInput key={`${adding.folder}-${adding.mode}`} adding={adding} workspace={workspace} onCreate={onCreate} onCancel={() => setAdding(null)} depth={depth + 1} />}
        {folder.folders.map((child) => folderRows(child, depth + 1))}
        {folder.files.map((file) => fileRow(file, depth + 1))}
      </div>
    );
  };

  return (
    <Card className="flex min-w-0 flex-col overflow-hidden">
      <div className="flex items-center justify-between gap-2 border-b px-4 py-3">
        <span className="text-sm font-semibold">{t("FILES.FILES")}</span>
      </div>
      <div className="px-3 pt-3">
        <Input className="h-8" placeholder={t("FILES.FILTER")} aria-label={t("FILES.FILTER")} value={filter} onChange={(event) => setFilter(event.target.value)} />
      </div>
      <nav className="flex min-h-0 flex-1 flex-col overflow-y-auto px-2 py-2 text-sm" aria-label={t("FILES.FILES")}>
        {roots.map((root) => folderRows(root, 0))}
        {rootFiles.map((file) => fileRow(file, 0))}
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
        <span className="flex flex-wrap items-center gap-1">
          <Link to={scoped(FUNCTION_APP_ROUTES.MIDDLEWARE_LIST)} className="font-semibold text-primary hover:underline">
            {t("FILES.ALL_MIDDLEWARE")}
          </Link>
          <span>·</span>
          <Link to={scoped(FUNCTION_APP_ROUTES.PACKAGES)} className="font-semibold text-primary hover:underline">
            {t("DETAIL.PACKAGES_LINK")}
          </Link>
        </span>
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
