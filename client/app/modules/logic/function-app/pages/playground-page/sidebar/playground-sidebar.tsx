import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Search } from "lucide-react";
import { formatUiDate } from "@/lib/ui-locale";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { KindBadge, Segmented } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import { FunctionsGroup, SavedGroup } from "@/modules/logic/function-app/pages/playground-page/sidebar/collections-tree";
import type { ISavedFolder, ISavedRequest } from "@/modules/logic/function-app/types/playground.types";
import type { ICollectionEntry, IDeployedFunction } from "@/modules/logic/function-app/utils/playground/collections";
import { dayOf, searchHistory, type HistoryDay, type IHistoryEntry } from "@/modules/logic/function-app/utils/playground/history";
import { badgeOf, labelOf } from "@/modules/logic/function-app/utils/playground/model";

const clock = (at: number) => formatUiDate(new Date(at), { intl: { hour: "2-digit", minute: "2-digit", hour12: false } });

const resultClass = (entry: IHistoryEntry) => {
  if (entry.status >= 500 || entry.label === "failed") return "bg-red-100 text-red-800";
  if (entry.status >= 400) return "bg-warning-100 text-warning-800";
  if (entry.status > 0 || entry.label === "done") return "bg-green-100 text-green-800";
  return "bg-muted text-foreground";
};

const DAYS: { day: HistoryDay; key: string }[] = [
  { day: "today", key: "PG.TODAY" },
  { day: "yesterday", key: "PG.YESTERDAY" },
  { day: "older", key: "PG.OLDER" },
];

const HistoryList = ({ entries, search, onLoad }: Readonly<{ entries: IHistoryEntry[]; search: string; onLoad: (entry: IHistoryEntry) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const shown = searchHistory(entries, search);
  return (
    <div className="flex flex-col gap-2">
      {shown.length === 0 && <p className="px-2 text-xs text-low-emphasis">{t("PG.NO_HISTORY")}</p>}
      {DAYS.map(({ day, key }) => {
        const list = shown.filter((entry) => dayOf(entry.at) === day);
        if (list.length === 0) return null;
        return (
          <section key={day} className="flex flex-col">
            <span className="px-2 py-1 text-xs text-low-emphasis">{t(key)}</span>
            <ul>
              {list.map((entry) => (
                <li key={entry.id}>
                  <button type="button" className="flex w-full items-center gap-2 rounded-sm px-2 py-1 text-left text-xs hover:bg-muted" onClick={() => onLoad(entry)}>
                    <KindBadge text={badgeOf(entry.request)} />
                    <code className="min-w-0 flex-1 truncate font-mono" title={labelOf({ ...entry.request, name: "" })}>{labelOf({ ...entry.request, name: "" })}</code>
                    <span className={cn("rounded-sm px-1.5 text-[10px] font-semibold", resultClass(entry))}>{entry.status > 0 ? entry.status : t(`PG.RESULT_${entry.label.toUpperCase()}`)}</span>
                    <span className="shrink-0 text-low-emphasis">{clock(entry.at)}</span>
                  </button>
                </li>
              ))}
            </ul>
          </section>
        );
      })}
      <p className="px-2 text-xs text-low-emphasis">{t("PG.HISTORY_NOTE")}</p>
    </div>
  );
};

interface IPlaygroundSidebarProps {
  functions: IDeployedFunction[];
  folders: ISavedFolder[];
  saved: ISavedRequest[];
  savedLoading: boolean;
  history: IHistoryEntry[];
  selectedKey: string | null;
  selectedSavedId: string | null;
  onOpenEntry: (fn: IDeployedFunction, entry: ICollectionEntry) => void;
  onRunSchedule: (fn: IDeployedFunction, entry: ICollectionEntry) => void;
  onOpenSaved: (request: ISavedRequest) => void;
  onDeleteSaved: (request: ISavedRequest) => void;
  onDeleteFolder: (folder: ISavedFolder) => void;
  onNewFolder: (name: string) => void;
  onLoadHistory: (entry: IHistoryEntry) => void;
}

/** Left column: search, then Collections (functions + saved requests) or History (my last calls). */
export const PlaygroundSidebar = (props: Readonly<IPlaygroundSidebarProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [view, setView] = useState<"collections" | "history">("collections");
  const [search, setSearch] = useState("");
  return (
    <aside className="flex max-h-80 min-h-0 flex-col gap-3 overflow-hidden border-b p-3 lg:max-h-none lg:border-b-0 lg:border-r" aria-label={t("PG.SIDEBAR")}>
      <div className="flex items-center gap-2 rounded-md border px-2">
        <Search className="h-4 w-4 text-low-emphasis" aria-hidden="true" />
        <input aria-label={t("PG.SEARCH_REQUESTS")} placeholder={t("PG.SEARCH_REQUESTS")} className="h-8 min-w-0 flex-1 bg-transparent text-sm outline-hidden" value={search} onChange={(event) => setSearch(event.target.value)} />
      </div>
      <Segmented
        label={t("PG.SIDEBAR")}
        value={view}
        onChange={setView}
        options={[
          { value: "collections", label: t("PG.COLLECTIONS") },
          { value: "history", label: t("PG.HISTORY") },
        ]}
      />
      <div className="flex min-h-0 flex-1 flex-col gap-3 overflow-y-auto">
        {view === "collections" ? (
          <>
            <FunctionsGroup functions={props.functions} search={search} selectedKey={props.selectedKey} onOpenEntry={props.onOpenEntry} onRunSchedule={props.onRunSchedule} />
            <SavedGroup
              folders={props.folders}
              requests={props.saved}
              isLoading={props.savedLoading}
              search={search}
              selectedId={props.selectedSavedId}
              onOpen={props.onOpenSaved}
              onDelete={props.onDeleteSaved}
              onDeleteFolder={props.onDeleteFolder}
              onNewFolder={props.onNewFolder}
            />
          </>
        ) : (
          <HistoryList entries={props.history} search={search} onLoad={props.onLoadHistory} />
        )}
      </div>
    </aside>
  );
};
