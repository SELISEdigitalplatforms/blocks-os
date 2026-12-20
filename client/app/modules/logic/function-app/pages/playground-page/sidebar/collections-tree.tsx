import { useEffect, useRef, useState, type ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ChevronDown, ChevronRight, Folder, FolderOpen, Play, Plus, Sigma, Trash2 } from "lucide-react";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { formatUiNumber } from "@/lib/ui-locale";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useSavedRequests } from "@/modules/logic/function-app/hooks/use-saved-requests";
import { KindBadge } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import type { ISavedFolder, ISavedRequest } from "@/modules/logic/function-app/types/playground.types";
import type { ICollectionEntry, IDeployedFunction } from "@/modules/logic/function-app/utils/playground/collections";
import { STORAGE_WARN_PERCENT } from "@/modules/logic/function-app/utils/limits";
import { badgeOf } from "@/modules/logic/function-app/utils/playground/model";

const ROW = "flex w-full items-center gap-2 rounded-sm px-2 py-1 text-left text-xs hover:bg-muted";

const Toggle = ({ open, label, onClick, children }: Readonly<{ open: boolean; label: string; onClick: () => void; children: ReactNode }>) => (
  <button type="button" aria-expanded={open} aria-label={label} className={ROW} onClick={onClick}>
    {open ? <ChevronDown className="h-3.5 w-3.5 shrink-0" aria-hidden="true" /> : <ChevronRight className="h-3.5 w-3.5 shrink-0" aria-hidden="true" />}
    {children}
  </button>
);

const entryBadge = (entry: ICollectionEntry) => badgeOf({ kind: entry.kind, method: entry.method });

interface IFunctionsGroupProps {
  functions: IDeployedFunction[];
  search: string;
  selectedKey: string | null;
  onOpenEntry: (fn: IDeployedFunction, entry: ICollectionEntry) => void;
  onRunSchedule: (fn: IDeployedFunction, entry: ICollectionEntry) => void;
}

const FunctionNode = ({ fn, selectedKey, onOpenEntry, onRunSchedule, startOpen }: Readonly<Omit<IFunctionsGroupProps, "functions" | "search"> & { fn: IDeployedFunction; startOpen: boolean }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [open, setOpen] = useState(startOpen);
  return (
    <li>
      <Toggle open={open || startOpen} label={fn.name || fn.id} onClick={() => setOpen((value) => !value)}>
        <code className="truncate font-mono" title={fn.id}>
          {fn.name || fn.id}
        </code>
      </Toggle>
      {(open || startOpen) && (
        <ul className="ml-4">
          {fn.entries.length === 0 && <li className="px-2 py-1 text-xs text-low-emphasis">{t("PG.NOTHING_TO_CALL")}</li>}
          {fn.entries.map((entry) => (
            <li key={entry.key} className="group flex items-center">
              <button
                type="button"
                className={cn(ROW, "min-w-0 flex-1", selectedKey === entry.key && "bg-primary/10 font-semibold text-primary")}
                onClick={() => onOpenEntry(fn, entry)}
              >
                <KindBadge text={entryBadge(entry)} />
                <span className="truncate font-mono" title={entry.kind === "http" ? entry.path : entry.label}>{entry.kind === "http" ? entry.path : entry.label}</span>
              </button>
              {entry.kind === "schedule" && (
                <button
                  type="button"
                  className="mr-1 hidden shrink-0 items-center gap-1 rounded-sm border bg-background px-1.5 py-0.5 text-[11px] group-hover:flex group-focus-within:flex"
                  onClick={() => onRunSchedule(fn, entry)}
                >
                  <Play className="h-3 w-3" aria-hidden="true" />
                  <span>{t("PG.RUN_NOW")}</span>
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
    </li>
  );
};

const matches = (fn: IDeployedFunction, text: string) =>
  !text || fn.id.toLowerCase().includes(text) || fn.name.toLowerCase().includes(text) || fn.entries.some((entry) => `${entry.label} ${entry.path}`.toLowerCase().includes(text));

/** "From your functions": the live version's functions and what each can be started with. */
export const FunctionsGroup = ({ functions, search, selectedKey, onOpenEntry, onRunSchedule }: Readonly<IFunctionsGroupProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [open, setOpen] = useState(true);
  const text = search.trim().toLowerCase();
  const shown = functions.filter((fn) => matches(fn, text));
  return (
    <section className="flex flex-col">
      <div className="flex items-center">
        <Toggle open={open} label={t("PG.FROM_FUNCTIONS")} onClick={() => setOpen((value) => !value)}>
          <Sigma className="h-3.5 w-3.5" aria-hidden="true" />
          <span className="text-sm font-semibold">{t("PG.FROM_FUNCTIONS")}</span>
        </Toggle>
        <span className="px-2 text-[11px] text-low-emphasis">{t("PG.AUTO")}</span>
      </div>
      {open && (
        <ul className="ml-2">
          {shown.length === 0 && <li className="px-2 py-1 text-xs text-low-emphasis">{t("PG.NO_FUNCTIONS_MATCH")}</li>}
          {shown.map((fn) => (
            <FunctionNode key={fn.id} fn={fn} startOpen={!!text} selectedKey={selectedKey} onOpenEntry={onOpenEntry} onRunSchedule={onRunSchedule} />
          ))}
        </ul>
      )}
    </section>
  );
};

interface ISavedGroupProps {
  folders: ISavedFolder[];
  requests: ISavedRequest[];
  isLoading: boolean;
  search: string;
  selectedId: string | null;
  onOpen: (request: ISavedRequest) => void;
  onDelete: (request: ISavedRequest) => void;
  onDeleteFolder: (folder: ISavedFolder) => void;
  onNewFolder: (name: string) => void;
}

const SavedRow = ({ request, selected, onOpen, onDelete }: Readonly<{ request: ISavedRequest; selected: boolean; onOpen: () => void; onDelete: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <li className="group flex items-center">
      <button type="button" className={cn(ROW, "min-w-0 flex-1", selected && "bg-primary/10 font-semibold text-primary")} onClick={onOpen}>
        <KindBadge text={badgeOf(request)} />
        <span className="truncate" title={request.name}>{request.name}</span>
      </button>
      <button type="button" aria-label={t("PG.DELETE_REQUEST", { name: request.name })} className="mr-1 hidden rounded-sm p-1 text-medium-emphasis hover:text-error group-hover:block group-focus-within:block" onClick={onDelete}>
        <Trash2 className="h-3.5 w-3.5" />
      </button>
    </li>
  );
};

const NewFolder = ({ onCreate }: Readonly<{ onCreate: (name: string) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [name, setName] = useState<string | null>(null);
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (name === "") input.current?.focus();
  }, [name]);
  if (name === null) {
    return (
      <button type="button" className="flex shrink-0 items-center whitespace-nowrap gap-1 px-2 py-1 text-xs font-semibold text-primary hover:underline" onClick={() => setName("")}>
        <Plus className="h-3.5 w-3.5" aria-hidden="true" />
        <span>{t("PG.NEW_FOLDER")}</span>
      </button>
    );
  }
  const done = () => {
    if (name.trim()) onCreate(name.trim());
    setName(null);
  };
  return (
    <input
      aria-label={t("PG.FOLDER_NAME")}
      className="mx-2 h-7 rounded-sm border bg-background px-2 text-xs outline-hidden focus:border-primary"
      ref={input}
      maxLength={120}
      value={name}
      onChange={(event) => setName(event.target.value)}
      onBlur={done}
      onKeyDown={(event) => {
        if (event.key === "Enter") done();
        if (event.key === "Escape") setName(null);
      }}
    />
  );
};

/** "My saved requests": folders and requests saved by the team of this project. */
/** "37 / 200": saved requests of the project against the OS cap (from the same list answer); yellow from 80 %. */
const SavedCount = ({ count }: Readonly<{ count: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const max = useSavedRequests().data?.maxRequests;
  if (!max) return null;
  const near = count * 100 >= max * STORAGE_WARN_PERCENT;
  return (
    <span className={cn("ml-auto px-2 text-[11px]", near ? "text-warning-800" : "text-low-emphasis")} title={t("LIMITS.SAVED_REQUESTS")} data-testid="saved-count">
      {t("LIMITS.OF", { count: formatUiNumber(count), max: formatUiNumber(max) })}
    </span>
  );
};

export const SavedGroup = ({ folders, requests, isLoading, search, selectedId, onOpen, onDelete, onDeleteFolder, onNewFolder }: Readonly<ISavedGroupProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [open, setOpen] = useState(true);
  const [closed, setClosed] = useState<ReadonlySet<string>>(new Set());
  const text = search.trim().toLowerCase();
  const shown = requests.filter((request) => !text || `${request.name} ${request.path}`.toLowerCase().includes(text));
  const row = (request: ISavedRequest) => (
    <SavedRow key={request.id} request={request} selected={selectedId === request.id} onOpen={() => onOpen(request)} onDelete={() => onDelete(request)} />
  );
  const toggleFolder = (id: string) =>
    setClosed((current) => {
      const next = new Set(current);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  return (
    <section className="flex flex-col">
      <div className="flex items-center">
        <Toggle open={open} label={t("PG.MY_SAVED")} onClick={() => setOpen((value) => !value)}>
          <Folder className="h-3.5 w-3.5" aria-hidden="true" />
          <span className="text-sm font-semibold">{t("PG.MY_SAVED")}</span>
        </Toggle>
        <span className="px-2 text-[11px] text-low-emphasis">{t("PG.TEAM")}</span>
        <SavedCount count={requests.length} />
      </div>
      {open && isLoading && <Skeleton className="mx-2 h-16" />}
      {open && !isLoading && (
        <ul className="ml-2">
          {folders.map((folder) => {
            const folderOpen = !closed.has(folder.id) || !!text;
            return (
              <li key={folder.id} className="group/folder">
                <div className="flex items-center">
                  <Toggle open={folderOpen} label={folder.name} onClick={() => toggleFolder(folder.id)}>
                    {folderOpen ? <FolderOpen className="h-3.5 w-3.5" aria-hidden="true" /> : <Folder className="h-3.5 w-3.5" aria-hidden="true" />}
                    <span className="truncate" title={folder.name}>{folder.name}</span>
                  </Toggle>
                  <button type="button" aria-label={t("PG.DELETE_FOLDER", { name: folder.name })} className="mr-1 hidden rounded-sm p-1 text-medium-emphasis hover:text-error group-hover/folder:block group-focus-within/folder:block" onClick={() => onDeleteFolder(folder)}>
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
                {folderOpen && <ul className="ml-4">{shown.filter((request) => request.folderId === folder.id).map(row)}</ul>}
              </li>
            );
          })}
          {shown.filter((request) => !request.folderId || !folders.some((folder) => folder.id === request.folderId)).map(row)}
          {requests.length === 0 && <li className="px-2 py-1 text-xs text-low-emphasis">{t("PG.NO_SAVED")}</li>}
        </ul>
      )}
      <NewFolder onCreate={onNewFolder} />
    </section>
  );
};

