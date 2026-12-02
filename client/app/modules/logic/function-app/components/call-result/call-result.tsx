import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Badge } from "@/components/ui-kits/badge/badge";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { prettyJson, useRunTail } from "@/modules/logic/function-app/hooks/use-function-call";
import type { IFunctionCallResult } from "@/modules/logic/function-app/services/function-app.service";
import type { IRunLogLine } from "@/modules/logic/function-app/types/function-app.types";
import { formatTimeOfDay } from "@/modules/logic/functions/utils/format";

type ResultTab = "body" | "headers" | "logs";

export const statusVariant = (status: number): "success" | "warning" | "error" => {
  if (status >= 500) return "error";
  if (status >= 400) return "warning";
  return "success";
};

const LEVEL_CLASS: Record<string, string> = {
  info: "text-blue-700",
  warn: "text-warning-800",
  error: "text-error",
};

export const LogLines = ({ lines, emptyText }: { lines: IRunLogLine[]; emptyText: string }) => {
  if (lines.length === 0) return <p className="px-3 py-2 text-xs text-medium-emphasis">{emptyText}</p>;
  return (
    <ol className="flex flex-col font-mono text-xs">
      {lines.map((line) => (
        <li key={`${line.podName}-${line.seq}-${line.at}`} className="flex gap-3 px-3 py-1">
          <span className="shrink-0 text-low-emphasis">{formatTimeOfDay(line.at)}</span>
          <span className={cn("w-10 shrink-0", LEVEL_CLASS[line.level] ?? "text-medium-emphasis")}>{line.level}</span>
          <span className="min-w-0 whitespace-pre-wrap break-words">{line.message}</span>
        </li>
      ))}
    </ol>
  );
};

interface ICallResultProps {
  result: IFunctionCallResult;
  sentAt: number;
  onOpenRun?: (requestId: string) => void;
}

/** What the caller got back: status, time, size, body, headers, and the run's log lines once the run is reported. */
export const CallResult = ({ result, sentAt, onOpenRun }: ICallResultProps) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [tab, setTab] = useState<ResultTab>("body");
  const tail = useRunTail(result.requestId, sentAt);
  const lines = tail.data?.lines ?? [];
  const tabs: { value: ResultTab; label: string }[] = [
    { value: "body", label: t("CALL.BODY") },
    { value: "headers", label: t("CALL.HEADERS") },
    { value: "logs", label: t("CALL.LOGS", { count: lines.length }) },
  ];

  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center gap-2 text-xs">
        <Badge variant={statusVariant(result.status)} className="rounded-md">
          {result.status} {result.statusText}
        </Badge>
        <span className="text-medium-emphasis">{t("CALL.STATS", { ms: result.durationMs, bytes: result.bytes })}</span>
        {result.requestId && onOpenRun && (
          <button type="button" className="ml-auto font-semibold text-primary hover:underline" onClick={() => onOpenRun(result.requestId as string)}>
            {t("CALL.OPEN_RUN")}
          </button>
        )}
      </div>
      <div className="flex border-b">
        {tabs.map((item) => (
          <button
            key={item.value}
            type="button"
            className={cn(
              "border-b-2 px-3 py-2 font-mono text-xs",
              tab === item.value ? "border-primary font-semibold text-primary" : "border-transparent text-medium-emphasis",
            )}
            onClick={() => setTab(item.value)}
          >
            {item.label}
          </button>
        ))}
      </div>
      {tab === "body" && (
        <pre className="max-h-72 overflow-auto rounded-md bg-surface-app p-3 font-mono text-xs">{prettyJson(result.body) || t("CALL.EMPTY_BODY")}</pre>
      )}
      {tab === "headers" && (
        <dl className="grid max-h-72 grid-cols-[auto_1fr] gap-x-3 gap-y-1 overflow-auto rounded-md bg-surface-app p-3 font-mono text-xs">
          {Object.entries(result.headers).map(([name, value]) => (
            <div key={name} className="contents">
              <dt className="text-medium-emphasis">{name}</dt>
              <dd className="break-all">{value}</dd>
            </div>
          ))}
        </dl>
      )}
      {tab === "logs" && (
        <div className="max-h-72 overflow-auto rounded-md bg-surface-app py-1">
          <LogLines lines={lines} emptyText={result.requestId ? t("CALL.NO_LOGS_YET") : t("CALL.NO_REQUEST_ID")} />
        </div>
      )}
    </div>
  );
};
