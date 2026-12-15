import { useT } from "@seliseblocks/genesis-os";
import { Braces, Plus, X } from "lucide-react";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { KindBadge } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import { badgeOf, labelOf, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

interface IRequestTabsProps {
  tabs: IRequestDraft[];
  activeId: string;
  dirty: ReadonlySet<string>;
  variableCount: number;
  onSelect: (id: string) => void;
  onClose: (id: string) => void;
  onAdd: () => void;
  onVariables: () => void;
}

/** The open requests: method + name, a dot when not saved, close, and +. */
export const RequestTabs = ({ tabs, activeId, dirty, variableCount, onSelect, onClose, onAdd, onVariables }: Readonly<IRequestTabsProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <div className="flex shrink-0 items-stretch border-b">
      <div className="flex min-w-0 flex-1 overflow-x-auto" role="tablist" aria-label={t("PG.OPEN_REQUESTS")}>
        {tabs.map((tab) => {
          const active = tab.id === activeId;
          return (
            <div key={tab.id} className={cn("group flex shrink-0 items-center gap-1 border-r border-t-2 px-3 py-2", active ? "border-t-primary bg-background" : "border-t-transparent")}>
              <button type="button" role="tab" aria-selected={active} className="flex items-center gap-2 text-xs" onClick={() => onSelect(tab.id)}>
                <KindBadge text={badgeOf(tab)} />
                <span className="max-w-[180px] truncate" title={labelOf(tab)}>{labelOf(tab)}</span>
                {dirty.has(tab.id) && <span className="h-1.5 w-1.5 rounded-full bg-warning-500" title={t("PG.NOT_SAVED")} aria-label={t("PG.NOT_SAVED")} />}
              </button>
              <button type="button" className="rounded-sm p-0.5 text-low-emphasis hover:text-foreground" aria-label={t("PG.CLOSE_TAB", { name: labelOf(tab) })} onClick={() => onClose(tab.id)}>
                <X className="h-3 w-3" />
              </button>
            </div>
          );
        })}
        <button type="button" className="shrink-0 px-3 text-medium-emphasis hover:text-foreground" aria-label={t("PG.NEW_TAB")} onClick={onAdd}>
          <Plus className="h-4 w-4" />
        </button>
      </div>
      <button type="button" className="flex shrink-0 items-center gap-1 px-3 text-xs text-medium-emphasis hover:text-foreground" onClick={onVariables}>
        <Braces className="h-3.5 w-3.5" aria-hidden="true" />
        <span>{t("PG.VARIABLES_COUNT", { count: variableCount })}</span>
      </button>
    </div>
  );
};
