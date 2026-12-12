import { useCallback, useMemo, useState, type KeyboardEvent, type ReactNode } from "react";
import { ChevronDown, ChevronRight, CopyMinus, FileJson, FilePlus2, FolderPlus, Pencil, Settings, Trash2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { ConfirmDialog } from "@/components/confirm-dialog/confirm-dialog";
import { FUNCTION_APP_MODULE, WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { openFile, runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { renameTarget, settingsFileOf } from "@/modules/logic/function-app/components/workbench/explorer/explorer-moves";
import {
  ancestorsOf,
  buildExplorerTree,
  EXPLORER_ROOTS,
  parentOf,
  visibleRows,
  type IExplorerRow,
} from "@/modules/logic/function-app/components/workbench/explorer/explorer-tree";
import { FileContextMenu, type IFileMenuAt } from "@/modules/logic/function-app/components/workbench/explorer/file-context-menu";
import { NameInput } from "@/modules/logic/function-app/components/workbench/explorer/name-input";
import { useExplorerActions } from "@/modules/logic/function-app/components/workbench/explorer/use-explorer-actions";
import { FileIcon } from "@/modules/logic/function-app/components/workbench/parts/file-icon";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { newFilePath } from "@/modules/logic/function-app/utils/new-file";
import { functionIdOf, isActionsFile, presentFiles } from "@/modules/logic/function-app/utils/workspace";
import { maxSubFoldersOf, useFnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import type { IFnRules } from "@/modules/logic/function-app/types/fn-rules.types";

/** Tree indent per level (px) and the left padding of level 0, as in VS Code. */
const INDENT = 12;
const PAD = 8;
const indentOf = (depth: number) => PAD + depth * INDENT;
const ICON = "h-3.5 w-3.5";
const NEW_FILE_KEY = "WORKBENCH.NEW_FILE";
const NEW_FOLDER_KEY = "WORKBENCH.NEW_FOLDER";

interface IAdding {
  folder: string;
  mode: "file" | "folder";
}

/** A folder at the deepest level cannot take a sub-folder (the service's rule for functions/ and middleware/). */
const canNest = (folder: string, rules: IFnRules) => folder.split("/").length - 2 < maxSubFoldersOf(folder, rules);

interface IRowActionsProps {
  row: IExplorerRow;
  onAdd: (adding: IAdding) => void;
  onRename: () => void;
  onDelete: () => void;
}

/** Hover actions of a row: new file/folder on folders, settings on functions and middleware, rename and delete. */
const RowActions = ({ row, onAdd, onRename, onDelete }: Readonly<IRowActionsProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const rules = useFnRules();
  const { node } = row;
  const isFolder = node.type === "folder";
  const fixed = isFolder && node.isRoot;
  const isRootFile = !isFolder && (!node.path.includes("/") || isActionsFile(node.path));
  const action = (label: string, icon: ReactNode, run: () => void) => (
    <button type="button" className="wb-icon-btn" title={label} aria-label={label} onClick={run}>
      {icon}
    </button>
  );
  return (
    <span className="wb-row-acts wb-row-acts-inline">
      {isFolder && action(t(NEW_FILE_KEY), <FilePlus2 className={ICON} />, () => onAdd({ folder: node.path, mode: "file" }))}
      {isFolder &&
        canNest(node.path, rules) &&
        action(t(NEW_FOLDER_KEY), <FolderPlus className={ICON} />, () => onAdd({ folder: node.path, mode: "folder" }))}
      {!fixed && !isRootFile && !(node.type === "file" && node.deleted) && action(t("WORKBENCH.RENAME"), <Pencil className={ICON} />, onRename)}
      {!fixed && !(node.type === "file" && node.deleted) && action(t("WORKBENCH.DELETE"), <Trash2 className={ICON} />, onDelete)}
      {!isFolder &&
        !node.deleted &&
        !functionIdOf(node.path) &&
        settingsFileOf(node.path) &&
        action(t("WORKBENCH.OPEN_SETTINGS"), <Settings className={ICON} />, () => runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, node.path))}
    </span>
  );
};

/**
 * The Explorer view: the workspace as a tree (functions/, middleware/, lib/, root files) with change marks against the
 * last saved version, inline new file / folder, rename and delete. Opening a file opens it in the focused editor group.
 */
export const ExplorerView = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const projectName = useProjectStore((state) => state.selectedProject?.name);
  const { workspace, create, rename, remove, isBusy } = useExplorerActions();
  const focusedPath = useEditorStore((state) => {
    const tab = activeTab(state.layout);
    return tab?.kind === "file" ? tab.target : null;
  });
  const [expanded, setExpanded] = useState<Set<string>>(() => new Set(EXPLORER_ROOTS));
  const [selected, setSelected] = useState<string | null>(null);
  const [adding, setAdding] = useState<IAdding | null>(null);
  const [renaming, setRenaming] = useState<string | null>(null);
  const [pendingDelete, setPendingDelete] = useState<string | null>(null);
  const [menuAt, setMenuAt] = useState<IFileMenuAt | null>(null);
  const closeMenu = useCallback(() => setMenuAt(null), []);
  const tree = useMemo(() => buildExplorerTree(workspace), [workspace]);
  const rows = visibleRows(tree, expanded);
  const hasActionsFile = presentFiles(workspace).some((file) => isActionsFile(file.path));

  // The focused editor's file is revealed: its folders open and its row is selected (adjusted while rendering, when the
  // focused file changes).
  const [revealed, setRevealed] = useState<string | null>(null);
  if (focusedPath !== revealed) {
    setRevealed(focusedPath);
    if (focusedPath) {
      setSelected(focusedPath);
      const missing = ancestorsOf(focusedPath).filter((folder) => !expanded.has(folder));
      if (missing.length) setExpanded(new Set([...expanded, ...missing]));
    }
  }

  const toggle = (path: string) =>
    setExpanded((current) => {
      const next = new Set(current);
      if (next.has(path)) next.delete(path);
      else next.add(path);
      return next;
    });

  const startAdding = (next: IAdding) => {
    setExpanded((current) => new Set([...current, next.folder]));
    setRenaming(null);
    setAdding(next);
  };

  /** Where the header's new file / folder buttons add: the selected folder, or the selected file's folder. */
  const targetFolder = () => {
    if (!selected) return WORKSPACE_PATHS.FUNCTIONS;
    const folder = selected.endsWith("/") ? selected : parentOf(selected);
    return EXPLORER_ROOTS.some((root) => folder.startsWith(root)) ? folder : WORKSPACE_PATHS.FUNCTIONS;
  };

  const open = (row: IExplorerRow) => {
    setSelected(row.node.path);
    if (row.node.type === "folder") toggle(row.node.path);
    else if (!row.node.deleted) openFile(row.node.path);
  };

  const onRowKey = (event: KeyboardEvent, row: IExplorerRow) => {
    const fixed = row.node.type === "folder" && row.node.isRoot;
    if (event.key === "F2" && !fixed) {
      event.preventDefault();
      setRenaming(row.node.path);
    }
    if (event.key === "Delete" && !fixed) {
      event.preventDefault();
      setPendingDelete(row.node.path);
    }
  };

  const addInput = (folder: string, depth: number) => {
    if (adding?.folder !== folder) return null;
    const isFolder = adding.mode === "folder";
    return (
      <NameInput
        key={`${adding.folder}-${adding.mode}`}
        label={isFolder ? t("FILES.NEW_FOLDER_NAME") : t("FILES.NEW_FILE_NAME")}
        hint={isFolder ? t("NEW_FILE.NEEDS_FOLDER") : t("FILES.ADD_HINT")}
        indent={indentOf(depth) + 16}
        maxDepth={maxSubFoldersOf(folder)}
        check={(text) => newFilePath(folder, text, workspace, { needsFolder: isFolder }).problem}
        onSubmit={(text) => {
          const result = newFilePath(folder, text, workspace, { needsFolder: isFolder });
          return result.path ? create(result.path) : Promise.resolve(false);
        }}
        onCancel={() => setAdding(null)}
      />
    );
  };

  const rowView = (row: IExplorerRow) => {
    const { node, depth } = row;
    if (renaming === node.path) {
      return (
        <NameInput
          key={`rename-${node.path}`}
          label={t("WORKBENCH.RENAME")}
          initial={node.type === "file" ? node.name.replace(/\.ts$/, "") : node.name}
          indent={indentOf(depth) + 16}
          maxDepth={maxSubFoldersOf(node.path)}
          check={(text) => renameTarget(workspace, node.path, text).problem}
          onSubmit={(text) => {
            const result = renameTarget(workspace, node.path, text);
            return result.path ? rename(node.path, result.path) : Promise.resolve(result.problem === null);
          }}
          onCancel={() => setRenaming(null)}
        />
      );
    }
    const isFolder = node.type === "folder";
    const deleted = node.type === "file" && node.deleted;
    const labelClass = node.mark ? `wb-label wb-mark-${node.mark}` : "wb-label";
    return (
      <div key={node.path}>
        <div className="wb-row" data-selected={selected === node.path} data-deleted={deleted}>
          {depth > 0 && <span className="wb-guides" style={{ left: PAD + 8, width: depth * INDENT }} />}
          <button
            type="button"
            className="wb-row-main"
            style={{ paddingLeft: indentOf(depth) }}
            aria-expanded={isFolder ? row.expanded : undefined}
            disabled={deleted}
            onClick={() => open(row)}
            onKeyDown={(event) => onRowKey(event, row)}
            onContextMenu={(event) => {
              if (isFolder || deleted) return;
              event.preventDefault();
              setSelected(node.path);
              setMenuAt({ path: node.path, x: event.clientX, y: event.clientY });
            }}
          >
            <span className="wb-twistie" aria-hidden="true">
              {isFolder && (row.expanded ? <ChevronDown className="h-4 w-4" /> : <ChevronRight className="h-4 w-4" />)}
            </span>
            {!isFolder && <FileIcon path={node.path} />}
            <span className={labelClass}>{node.name}</span>
            {node.mark && <span className={`wb-mark wb-mark-${node.mark}`}>{isFolder ? "●" : node.mark}</span>}
          </button>
          <RowActions row={row} onAdd={startAdding} onRename={() => setRenaming(node.path)} onDelete={() => setPendingDelete(node.path)} />
          {!isFolder && !deleted && functionIdOf(node.path) && (
            <button
              type="button"
              className="wb-icon-btn wb-row-gear"
              title={t("WORKBENCH.OPEN_FUNCTION_SETTINGS", { name: node.name.replace(/\.ts$/, "") })}
              aria-label={t("WORKBENCH.OPEN_FUNCTION_SETTINGS", { name: node.name.replace(/\.ts$/, "") })}
              onClick={() => runCommand(WORKBENCH_COMMANDS.OPEN_SETTINGS, node.path)}
            >
              <Settings className={ICON} />
            </button>
          )}
        </div>
        {isFolder && row.expanded && addInput(node.path, depth + 1)}
      </div>
    );
  };

  const confirmDelete = async () => {
    if (!pendingDelete) return;
    await remove(pendingDelete);
    setPendingDelete(null);
  };

  return (
    <>
      <div className="wb-section-head">
        <ChevronDown className="h-4 w-4" aria-hidden="true" />
        <span className="min-w-0 truncate">{projectName || t("WORKBENCH.FILES")}</span>
        <span className="wb-acts">
          <button type="button" className="wb-icon-btn" title={t(NEW_FILE_KEY)} aria-label={t(NEW_FILE_KEY)} onClick={() => startAdding({ folder: targetFolder(), mode: "file" })}>
            <FilePlus2 className={ICON} />
          </button>
          {workspace && !hasActionsFile && (
            <button
              type="button"
              className="wb-icon-btn"
              title={t("WORKBENCH.NEW_ACTIONS_FILE")}
              aria-label={t("WORKBENCH.NEW_ACTIONS_FILE")}
              disabled={isBusy}
              onClick={() => {
                create(WORKSPACE_PATHS.ACTIONS).catch(() => undefined);
              }}
            >
              <FileJson className={ICON} />
            </button>
          )}
          <button type="button" className="wb-icon-btn" title={t(NEW_FOLDER_KEY)} aria-label={t(NEW_FOLDER_KEY)} onClick={() => startAdding({ folder: targetFolder(), mode: "folder" })}>
            <FolderPlus className={ICON} />
          </button>
          <button type="button" className="wb-icon-btn" title={t("WORKBENCH.COLLAPSE_ALL")} aria-label={t("WORKBENCH.COLLAPSE_ALL")} onClick={() => setExpanded(new Set())}>
            <CopyMinus className={ICON} />
          </button>
        </span>
      </div>
      <nav className="wb-tree" aria-label={t("WORKBENCH.FILES")} aria-busy={isBusy}>
        {rows.map(rowView)}
      </nav>
      {menuAt && <FileContextMenu at={menuAt} onClose={closeMenu} />}
      <ConfirmDialog
        open={pendingDelete !== null}
        onOpenChange={(next) => !next && setPendingDelete(null)}
        title={t("WORKBENCH.DELETE_TITLE", { name: pendingDelete ?? "" })}
        description={pendingDelete?.endsWith("/") ? t("WORKBENCH.DELETE_FOLDER_TEXT") : t("WORKBENCH.DELETE_FILE_TEXT")}
        confirmLabel={t("WORKBENCH.DELETE")}
        cancelLabel={t("common:CANCEL")}
        onConfirm={() => {
          confirmDelete().catch(() => undefined);
        }}
        isPending={isBusy}
        destructive
      />
    </>
  );
};
