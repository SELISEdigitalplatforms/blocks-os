import { useT } from "@seliseblocks/genesis-os";
import { RotateCcw } from "lucide-react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { formatUiDate } from "@/lib/ui-locale";
import { cn } from "@/lib/utils";
import { ProxyMethodBadge } from "@/modules/logic/proxy/components/proxy-method-badge";
import type { ProxyMethod } from "@/modules/logic/proxy/types";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { statusVariant } from "@/modules/logic/function-app/components/call-result/call-result";
import type { IFunctionEntry } from "@/modules/logic/function-app/types/settings.types";
import { primaryRoute } from "@/modules/logic/function-app/utils/function-list";
import type { IPlaygroundCall } from "@/modules/logic/function-app/utils/playground";

const clock = (at: number) => formatUiDate(new Date(at), { intl: { hour: "2-digit", minute: "2-digit", hour12: false } });

const FunctionList = ({ functions, selected, onPick }: Readonly<{ functions: IFunctionEntry[]; selected: string | null; onPick: (fn: IFunctionEntry) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <ul className="flex flex-col gap-0.5">
      {functions.map((fn) => {
        const route = primaryRoute(fn);
        return (
          <li key={fn.id}>
            <button
              type="button"
              disabled={!route}
              className={cn(
                "flex w-full items-center gap-2 rounded-sm px-2 py-1.5 text-left hover:bg-muted disabled:cursor-not-allowed disabled:opacity-60",
                selected === fn.id && "bg-primary/10 text-primary",
              )}
              onClick={() => onPick(fn)}
            >
              {route?.method ? (
                <ProxyMethodBadge method={route.method as ProxyMethod} />
              ) : (
                <Badge variant="secondary" className="rounded-md px-1.5 py-0 text-[10px] uppercase">
                  {route ? t("PLAYGROUND.ANY") : fn.triggers[0]}
                </Badge>
              )}
              <code className="truncate font-mono text-xs">{fn.name}</code>
            </button>
          </li>
        );
      })}
    </ul>
  );
};

const HistoryList = ({ calls, onLoad, onRunAgain, canRun }: Readonly<{ calls: IPlaygroundCall[]; onLoad: (call: IPlaygroundCall) => void; onRunAgain: (call: IPlaygroundCall) => void; canRun: boolean }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (calls.length === 0) return <p className="px-2 text-xs text-low-emphasis">{t("PLAYGROUND.NO_HISTORY")}</p>;
  return (
    <ul className="flex flex-col gap-0.5">
      {calls.map((call) => (
        <li key={call.id} className="flex items-center gap-1 rounded-sm hover:bg-muted">
          <button type="button" className="flex min-w-0 flex-1 items-center gap-2 px-2 py-1 text-left" onClick={() => onLoad(call)}>
            <span className="shrink-0 font-mono text-xs text-low-emphasis">{clock(call.at)}</span>
            <code className="min-w-0 flex-1 truncate font-mono text-xs">{call.functionId || call.path}</code>
            <Badge variant={statusVariant(call.status)} className="rounded-md px-1.5 py-0 text-[10px]">
              {call.status}
            </Badge>
          </button>
          <button
            type="button"
            className="shrink-0 rounded-sm p-1 text-medium-emphasis hover:text-primary disabled:opacity-50"
            aria-label={t("OS_PAGES.RUN_AGAIN")}
            title={t("OS_PAGES.RUN_AGAIN")}
            disabled={!canRun}
            onClick={() => onRunAgain(call)}
          >
            <RotateCcw className="h-3.5 w-3.5" />
          </button>
        </li>
      ))}
    </ul>
  );
};

interface ISidebarProps {
  functions: IFunctionEntry[];
  isLoading: boolean;
  selected: string | null;
  history: IPlaygroundCall[];
  canRun: boolean;
  onPick: (fn: IFunctionEntry) => void;
  onLoad: (call: IPlaygroundCall) => void;
  onRunAgain: (call: IPlaygroundCall) => void;
}

/** Left column of the Playground: the functions, and "My recent calls". */
export const PlaygroundSidebar = ({ functions, isLoading, selected, history, canRun, onPick, onLoad, onRunAgain }: Readonly<ISidebarProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="flex flex-col gap-4 p-3">
        <div className="flex flex-col gap-1.5">
          <span className="px-2 text-sm font-semibold">{t("PLAYGROUND.FUNCTIONS")}</span>
          {isLoading ? <Skeleton className="h-24 w-full" /> : <FunctionList functions={functions} selected={selected} onPick={onPick} />}
        </div>
        <div className="flex flex-col gap-1.5">
          <span className="px-2 text-sm font-semibold">{t("PLAYGROUND.HISTORY")}</span>
          <HistoryList calls={history} onLoad={onLoad} onRunAgain={onRunAgain} canRun={canRun} />
        </div>
      </CardContent>
    </Card>
  );
};
