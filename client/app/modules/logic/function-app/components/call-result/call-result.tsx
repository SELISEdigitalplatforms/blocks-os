import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { CheckCircle2, ChevronRight, XCircle } from "lucide-react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { prettyJson, useRunTail } from "@/modules/logic/function-app/hooks/use-function-call";
import type { IFunctionCallResult } from "@/modules/logic/function-app/services/function-app.service";
import type { IRunLogLine } from "@/modules/logic/function-app/types/function-app.types";
import { answerRows } from "@/modules/logic/function-app/utils/playground";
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
  /** The version that answered ("v12"), shown next to the size. */
  version?: string;
  onOpenRun?: (requestId: string) => void;
}

/** The answer: a flat JSON object as a Field / Value table, anything else as pretty text. */
const AnswerBody = ({ body }: Readonly<{ body: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const rows = answerRows(body);
  if (!rows) return <pre className="max-h-72 overflow-auto rounded-md bg-surface-app p-3 font-mono text-xs">{prettyJson(body) || t("CALL.EMPTY_BODY")}</pre>;
  return (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead>{t("OS_PAGES.FIELD")}</TableHead>
          <TableHead>{t("OS_PAGES.VALUE")}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {rows.map(([name, value]) => (
          <TableRow key={name}>
            <TableCell className="text-sm">{name}</TableCell>
            <TableCell className="font-mono text-sm">{value}</TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
};

/** Raw answer, headers and log lines: the part under "Show raw answer". */
const CallDetails = ({ result, lines }: Readonly<{ result: IFunctionCallResult; lines: IRunLogLine[] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [tab, setTab] = useState<ResultTab>("body");
  const tabs: { value: ResultTab; label: string }[] = [
    { value: "body", label: t("CALL.BODY") },
    { value: "headers", label: t("CALL.HEADERS") },
    { value: "logs", label: t("CALL.LOGS", { count: lines.length }) },
  ];
  return (
    <div className="flex flex-col gap-2">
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
      {tab === "body" && <pre className="max-h-72 overflow-auto rounded-md bg-surface-app p-3 font-mono text-xs">{result.body || t("CALL.EMPTY_BODY")}</pre>}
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

/** What the caller got back: "It worked · 200 · 38 ms", the answer, and the raw answer, headers and logs under Details. */
export const CallResult = ({ result, sentAt, version, onOpenRun }: Readonly<ICallResultProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [showDetails, setShowDetails] = useState(false);
  const tail = useRunTail(result.requestId, sentAt);
  const lines = tail.data?.lines ?? [];
  const worked = result.status < 400;
  const Icon = worked ? CheckCircle2 : XCircle;

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2 text-xs">
        <Badge variant={statusVariant(result.status)} className="rounded-md">
          {result.status} {result.statusText}
        </Badge>
        <span className="text-medium-emphasis">{[t("CALL.STATS", { ms: result.durationMs, bytes: result.bytes }), version].filter(Boolean).join(" · ")}</span>
        {result.requestId && onOpenRun && (
          <button type="button" className="ml-auto font-semibold text-primary hover:underline" onClick={() => onOpenRun(result.requestId as string)}>
            {t("CALL.OPEN_RUN")}
          </button>
        )}
      </div>
      <div className="flex items-center gap-2">
        <Icon className={cn("h-5 w-5 shrink-0", worked ? "text-success" : "text-error")} aria-hidden="true" />
        <p className="text-sm font-semibold">
          {t(worked ? "OS_PAGES.RESULT_WORKED" : "OS_PAGES.RESULT_FAILED", { status: result.status, ms: result.durationMs })}
        </p>
      </div>
      <AnswerBody body={result.body} />
      <button
        type="button"
        className="flex w-fit items-center gap-1 text-xs font-semibold text-primary hover:underline"
        aria-expanded={showDetails}
        onClick={() => setShowDetails((value) => !value)}
      >
        <ChevronRight className={cn("h-3.5 w-3.5 transition-transform", showDetails && "rotate-90")} aria-hidden="true" />
        <span>{t("OS_PAGES.DETAILS", { count: lines.length })}</span>
      </button>
      {showDetails && <CallDetails result={result} lines={lines} />}
    </div>
  );
};
