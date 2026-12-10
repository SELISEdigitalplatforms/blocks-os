import { useState, type ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ExternalLink } from "lucide-react";
import { Tabs, TabsContent, TabsList, TabsTrigger, underlineTabTriggerClass, underlineTabsListClass } from "@/components/ui-kits/tabs/tabs";
import { cn } from "@/lib/utils";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useRunTail } from "@/modules/logic/function-app/hooks/use-function-call";
import type { IRunState } from "@/modules/logic/function-app/hooks/use-playground-runner";
import { formatBytes, formatMs } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import { LogLines } from "@/modules/logic/function-app/pages/playground-page/response/log-lines";
import { ResponseBody, TestResults } from "@/modules/logic/function-app/pages/playground-page/response/response-body";
import { AccessExplain, FailedState, SendingState } from "@/modules/logic/function-app/pages/playground-page/response/response-states";
import { ResponseTimeline } from "@/modules/logic/function-app/pages/playground-page/response/response-timeline";
import type { IRunRecord } from "@/modules/logic/function-app/types/function-app.types";

type ResponseTab = "body" | "headers" | "cookies" | "logs" | "timeline" | "tests";

const statusClass = (status: number) => {
  if (status >= 500) return "bg-red-100 text-red-800";
  if (status >= 400) return "bg-warning-100 text-warning-800";
  return "bg-green-100 text-green-800";
};

const Pill = ({ className, children }: Readonly<{ className: string; children: ReactNode }>) => (
  <span className={cn("rounded-full px-2.5 py-0.5 text-xs font-semibold", className)}>{children}</span>
);

const WakeBadge = ({ coldStart, wakeMs }: Readonly<{ coldStart: boolean; wakeMs: number | null }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (!coldStart) return <Pill className="bg-muted text-foreground">{t("PG.WARM")}</Pill>;
  return <Pill className="bg-blue-50 text-blue-800">{wakeMs === null ? t("PG.WOKE_UP") : t("PG.WOKE_UP_MS", { time: formatMs(wakeMs) })}</Pill>;
};

const Count = ({ value }: Readonly<{ value: number }>) => <span className="ml-1 text-[11px] text-low-emphasis">{value}</span>;

const inboxOutcome = (run: IRunRecord | null, t: (key: string) => string) => {
  if (!run) return { text: t("PG.QUEUED"), className: "bg-muted text-medium-emphasis" };
  return run.outcome === "ok" ? { text: t("PG.DONE"), className: "bg-green-100 text-green-800" } : { text: t("PG.RUN_FAILED"), className: "bg-red-100 text-red-800" };
};

interface IResponsePanelProps {
  run: IRunState | undefined;
  onStop: () => void;
  onRetry: () => void;
  onOpenRun: (requestId: string) => void;
  onSaveExample: (() => void) | null;
  onEditTests: () => void;
  onAddToken: () => void;
}

/** The answer of the last run of this tab: status, time, size, warm or woke up, and Body / Headers / Logs / Timeline / Tests. */
export const ResponsePanel = ({ run, onStop, onRetry, onOpenRun, onSaveExample, onEditTests, onAddToken }: Readonly<IResponsePanelProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [tab, setTab] = useState<ResponseTab>("body");
  const requestId = run?.answer?.requestId ?? run?.runRequestId ?? null;
  const tail = useRunTail(run?.phase === "done" ? requestId : null, run?.sentAt ?? null);
  if (!run) return <p className="p-4 text-sm text-medium-emphasis">{t("PG.NO_ANSWER_YET")}</p>;
  if (run.phase === "sending") return <div className="p-4"><SendingState run={run} onStop={onStop} /></div>;
  if (run.phase === "failed") return <div className="p-4"><FailedState run={run} onRetry={onRetry} /></div>;

  const answer = run.answer;
  const record = tail.data?.run ?? null;
  const lines = tail.data?.lines ?? [];
  const coldStart = answer?.coldStart ?? record?.coldStart ?? false;
  const wakeMs = answer && record && coldStart ? Math.max(0, answer.durationMs - record.durationMs) : null;
  const tests = run.tests ?? [];
  const outcome = answer ? null : inboxOutcome(record, t);

  return (
    <div className="flex flex-col gap-3 p-4">
      <div className="flex flex-wrap items-center gap-3 text-xs">
        {answer && <Pill className={statusClass(answer.status)}>{`${answer.status} ${answer.statusText}`.trim()}</Pill>}
        {outcome && <Pill className={outcome.className}>{outcome.text}</Pill>}
        {answer && <span className="text-medium-emphasis">{formatMs(answer.durationMs)}</span>}
        {!answer && record && <span className="text-medium-emphasis">{formatMs(record.durationMs)}</span>}
        {answer && <span className="text-medium-emphasis">{formatBytes(answer.bytes)}</span>}
        {(answer || record) && <WakeBadge coldStart={coldStart} wakeMs={wakeMs} />}
        <div className="ml-auto flex items-center gap-4">
          {onSaveExample && answer && (
            <button type="button" className="font-semibold text-primary hover:underline" onClick={onSaveExample}>
              {t("PG.SAVE_AS_EXAMPLE")}
            </button>
          )}
          {requestId && (
            <button type="button" className="flex items-center gap-1 font-semibold text-primary hover:underline" onClick={() => onOpenRun(requestId)}>
              <span>{t("PG.OPEN_IN_RUNS")}</span>
              <ExternalLink className="h-3.5 w-3.5" aria-hidden="true" />
            </button>
          )}
        </div>
      </div>
      {answer && <AccessExplain status={answer.status} body={answer.body} signedIn={run.request.authMode !== "none"} onAddToken={onAddToken} />}
      <Tabs value={tab} onValueChange={(value) => setTab(value as ResponseTab)} className="flex flex-col gap-3">
        <TabsList className={cn(underlineTabsListClass, "overflow-x-auto overflow-y-hidden")}>
          <TabsTrigger value="body" className={underlineTabTriggerClass}>{t("PG.BODY")}</TabsTrigger>
          <TabsTrigger value="headers" className={underlineTabTriggerClass}>
            <span>{t("PG.HEADERS")}</span>
            <Count value={Object.keys(answer?.headers ?? {}).length} />
          </TabsTrigger>
          <TabsTrigger value="cookies" className={underlineTabTriggerClass}>{t("PG.COOKIES")}</TabsTrigger>
          <TabsTrigger value="logs" className={underlineTabTriggerClass}>
            <span>{t("PG.LOGS")}</span>
            <Count value={lines.length} />
          </TabsTrigger>
          <TabsTrigger value="timeline" className={underlineTabTriggerClass}>{t("PG.TIMELINE")}</TabsTrigger>
          <TabsTrigger value="tests" className={underlineTabTriggerClass}>
            <span>{t("PG.TESTS")}</span>
            {tests.length > 0 && <Count value={tests.filter((item) => item.passed).length} />}
          </TabsTrigger>
        </TabsList>
        <TabsContent value="body">
          {answer ? (
            <div className="flex flex-col gap-3 lg:flex-row">
              <ResponseBody body={answer.body} headers={answer.headers} />
              {tests.length > 0 && <TestResults results={tests} onEdit={onEditTests} />}
            </div>
          ) : (
            <p className="text-sm text-medium-emphasis">{t("PG.INBOX_NO_BODY")}</p>
          )}
        </TabsContent>
        <TabsContent value="headers">
          <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 rounded-md border p-3 font-mono text-xs">
            {Object.entries(answer?.headers ?? {}).map(([name, value]) => (
              <div key={name} className="contents">
                <dt className="text-medium-emphasis">{name}</dt>
                <dd className="break-all">{value}</dd>
              </div>
            ))}
          </dl>
        </TabsContent>
        <TabsContent value="cookies">
          <p className="text-sm text-medium-emphasis">{t("PG.COOKIES_HIDDEN")}</p>
        </TabsContent>
        <TabsContent value="logs">
          <div className="rounded-md border">
            <LogLines lines={lines} emptyText={requestId ? t("PG.NO_LOGS_YET") : t("PG.NO_REQUEST_ID")} />
          </div>
          {!answer && <p className="mt-2 text-xs text-medium-emphasis">{t("PG.INBOX_RETRIES")}</p>}
        </TabsContent>
        <TabsContent value="timeline">
          <ResponseTimeline clientMs={answer?.durationMs ?? null} run={record} coldStart={coldStart} functionId={run.request.functionId} lines={lines} />
        </TabsContent>
        <TabsContent value="tests">
          {tests.length > 0 ? <TestResults results={tests} onEdit={onEditTests} /> : <p className="text-sm text-medium-emphasis">{t("PG.NO_TESTS")}</p>}
        </TabsContent>
      </Tabs>
    </div>
  );
};
