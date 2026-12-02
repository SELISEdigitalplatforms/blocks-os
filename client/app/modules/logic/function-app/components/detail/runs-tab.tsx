import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ArrowLeft, Download, RotateCcw } from "lucide-react";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import { Input } from "@/components/ui-kits/input/input";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { Switch } from "@/components/ui-kits/switch/switch";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui-kits/table/table";
import { Pagination } from "@/modules/logic/components/ui-kits/pagination/pagination";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { Segmented } from "@/modules/logic/function-app/components/detail/trigger-cards";
import { LogLines, statusVariant } from "@/modules/logic/function-app/components/call-result/call-result";
import { useRun, useRuns } from "@/modules/logic/function-app/hooks/use-monitor";
import type { IRunLogLine, IRunRecord } from "@/modules/logic/function-app/types/function-app.types";
import { formatBytes } from "@/modules/logic/function-app/utils/format";
import { formatAbsoluteTime, formatDuration, formatRelativeTime } from "@/modules/logic/functions/utils/format";

const PAGE_SIZE = 20;
type OutcomeFilter = "all" | "ok" | "error";
type LevelFilter = "all" | "info" | "warn" | "error";

export const RunOutcome = ({ run }: { run: IRunRecord }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const label = run.outcome === "ok" ? t("RUNS.SUCCEEDED") : t("RUNS.FAILED");
  return (
    <Badge variant={run.outcome === "ok" ? "success" : "error"} className="w-fit rounded-md">
      {run.httpStatus ? `${run.httpStatus} · ${label}` : label}
    </Badge>
  );
};

const RunsTable = ({ runs, onOpen }: { runs: IRunRecord[]; onOpen: (requestId: string) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead>{t("RUNS.RUN")}</TableHead>
          <TableHead>{t("RUNS.STATUS")}</TableHead>
          <TableHead>{t("RUNS.TRIGGERED_BY")}</TableHead>
          <TableHead>{t("RUNS.DURATION")}</TableHead>
          <TableHead>{t("RUNS.POD")}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {runs.map((run) => (
          <TableRow key={`${run.requestId}-${run.podName}`} className="cursor-pointer" onClick={() => onOpen(run.requestId)}>
            <TableCell>
              <div className="flex flex-col">
                <code className="font-mono text-xs font-semibold">{run.requestId}</code>
                <span className="text-xs text-medium-emphasis" title={formatAbsoluteTime(run.endedAt)}>
                  {formatRelativeTime(run.endedAt)}
                </span>
              </div>
            </TableCell>
            <TableCell>
              <RunOutcome run={run} />
            </TableCell>
            <TableCell className="text-sm text-medium-emphasis">
              {run.trigger}
              {run.coldStart ? ` · ${t("RUNS.COLD_START")}` : ""}
            </TableCell>
            <TableCell className="text-sm">{formatDuration(run.durationMs)}</TableCell>
            <TableCell>
              <code className="font-mono text-xs text-medium-emphasis">{run.podName}</code>
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
};

/** The Runs tab: every call of the function, newest first; a row opens the run. */
export const RunsList = ({ functionId, onOpenRun }: { functionId: string; onOpenRun: (requestId: string) => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [page, setPage] = useState(0);
  const [outcome, setOutcome] = useState<OutcomeFilter>("all");
  const [autoRefresh, setAutoRefresh] = useState(false);
  const [search, setSearch] = useState("");
  const { data, isLoading, isError, refetch } = useRuns(functionId, page, PAGE_SIZE, { autoRefresh });
  const runs = (data?.items ?? []).filter((run) => outcome === "all" || run.outcome === outcome);

  const body = () => {
    if (isLoading) return <Skeleton className="h-40 w-full" />;
    if (isError) {
      return (
        <div className="flex flex-col items-center gap-2 py-10 text-sm text-medium-emphasis">
          <p>{t("RUNS.LOAD_FAILED")}</p>
          <Button size="sm" variant="outline" className="gap-1.5" onClick={() => refetch()}>
            <RotateCcw className="h-3.5 w-3.5" />
            {t("common:RETRY")}
          </Button>
        </div>
      );
    }
    if (runs.length === 0) return <p className="py-10 text-center text-sm text-medium-emphasis">{t("RUNS.EMPTY")}</p>;
    return <RunsTable runs={runs} onOpen={onOpenRun} />;
  };

  return (
    <Card>
      <CardHeader className="mb-2 flex flex-row flex-wrap items-center gap-3">
        <Segmented
          label={t("RUNS.STATUS")}
          value={outcome}
          onChange={setOutcome}
          options={[
            { value: "all", label: t("RUNS.ALL") },
            { value: "ok", label: t("RUNS.SUCCEEDED") },
            { value: "error", label: t("RUNS.FAILED") },
          ]}
        />
        <Input
          className="h-8 w-64"
          aria-label={t("RUNS.SEARCH")}
          placeholder={t("RUNS.SEARCH")}
          value={search}
          onChange={(event) => setSearch(event.target.value)}
          onKeyDown={(event) => event.key === "Enter" && search.trim() && onOpenRun(search.trim())}
        />
        <label className="ml-auto flex items-center gap-2 text-xs text-medium-emphasis">
          <Switch checked={autoRefresh} onCheckedChange={setAutoRefresh} />
          <span>{t("RUNS.AUTO_REFRESH")}</span>
        </label>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        {body()}
        <p className="text-xs text-medium-emphasis">{t("RUNS.EVERY_CALL")}</p>
        {(data?.totalCount ?? 0) > PAGE_SIZE && (
          <div className="flex justify-end">
            <Pagination
              totalCount={data?.totalCount ?? 0}
              page={page}
              pageSize={PAGE_SIZE}
              pageSizeOptions={[PAGE_SIZE]}
              onChange={setPage}
              onPageSizeChange={() => undefined}
            />
          </div>
        )}
      </CardContent>
    </Card>
  );
};

const downloadLogs = (requestId: string, lines: IRunLogLine[]) => {
  const text = lines.map((line) => `${line.at} ${line.level} ${line.message}`).join("\n");
  const url = URL.createObjectURL(new Blob([text], { type: "text/plain" }));
  const link = document.createElement("a");
  link.href = url;
  link.download = `${requestId}.log`;
  link.click();
  URL.revokeObjectURL(url);
};

const Fact = ({ label, value }: { label: string; value: string }) => (
  <div className="flex flex-col gap-0.5">
    <span className="text-xs text-medium-emphasis">{label}</span>
    <span className="text-sm font-medium">{value}</span>
  </div>
);

/** One run: outcome, facts, error code, and its log lines with search, level filter and download. */
export const RunDetail = ({ requestId, onBack }: { requestId: string; onBack: () => void }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data, isLoading, isError } = useRun(requestId);
  const [level, setLevel] = useState<LevelFilter>("all");
  const [search, setSearch] = useState("");
  const run = data?.runs[0];
  const lines = (data?.logs ?? []).filter(
    (line) => (level === "all" || line.level === level) && (!search || line.message.toLowerCase().includes(search.toLowerCase())),
  );

  const content = () => {
    if (isLoading) return <Skeleton className="h-40 w-full" />;
    if (isError || !run) return <p className="py-10 text-center text-sm text-medium-emphasis">{t("RUNS.NOT_FOUND")}</p>;
    return (
      <>
        <Card>
          <CardContent className="flex flex-col gap-4 p-5">
            <div className="flex flex-wrap items-center gap-3">
              <code className="font-mono text-sm font-semibold">{run.requestId}</code>
              <RunOutcome run={run} />
              <span className="text-xs text-medium-emphasis">
                {formatAbsoluteTime(run.endedAt)} ({formatRelativeTime(run.endedAt)}) · {t("RUNS.BY", { trigger: run.trigger })}
              </span>
            </div>
            <div className="grid grid-cols-2 gap-4 md:grid-cols-5">
              <Fact label={t("RUNS.DURATION")} value={formatDuration(run.durationMs)} />
              <Fact label={t("RUNS.POD")} value={run.podName} />
              <Fact label={t("RUNS.COLD_START")} value={run.coldStart ? t("RUNS.YES") : t("RUNS.NO")} />
              <Fact label={t("RUNS.BYTES_IN")} value={formatBytes(run.bytesIn)} />
              <Fact label={t("RUNS.BYTES_OUT")} value={formatBytes(run.bytesOut)} />
            </div>
            {run.errorCode && (
              <div className="rounded-md border border-red-200 bg-red-50 px-4 py-3">
                <code className="font-mono text-xs font-semibold text-red-800">{run.errorCode}</code>
                <p className="text-xs text-medium-emphasis">{t("RUNS.ERROR_HINT")}</p>
              </div>
            )}
            {run.httpStatus && (
              <Badge variant={statusVariant(run.httpStatus)} className="w-fit rounded-md">
                HTTP {run.httpStatus}
              </Badge>
            )}
          </CardContent>
        </Card>
        <Card>
          <CardContent className="flex flex-col gap-3 p-5">
            <div className="flex flex-wrap items-center gap-3">
              <span className="text-base font-semibold">{t("RUNS.LOGS")}</span>
              <Input className="h-8 w-56" aria-label={t("RUNS.LOG_SEARCH")} placeholder={t("RUNS.LOG_SEARCH")} value={search} onChange={(event) => setSearch(event.target.value)} />
              <Segmented
                label={t("RUNS.LEVEL")}
                value={level}
                onChange={setLevel}
                options={[
                  { value: "all", label: t("RUNS.ALL") },
                  { value: "info", label: t("RUNS.INFO") },
                  { value: "warn", label: t("RUNS.WARN") },
                  { value: "error", label: t("RUNS.ERROR") },
                ]}
              />
              <Button size="sm" variant="outline" className="ml-auto h-8 gap-1.5" onClick={() => downloadLogs(run.requestId, data?.logs ?? [])}>
                <Download className="h-3.5 w-3.5" />
                {t("RUNS.DOWNLOAD")}
              </Button>
            </div>
            <div className="max-h-96 overflow-auto rounded-md bg-surface-app py-1">
              <LogLines lines={lines} emptyText={t("RUNS.NO_LOGS")} />
            </div>
            <p className="text-xs text-medium-emphasis">{t("RUNS.LOGS_HINT")}</p>
          </CardContent>
        </Card>
      </>
    );
  };

  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button size="sm" variant="outline" className="gap-1.5" onClick={onBack}>
          <ArrowLeft className="h-3.5 w-3.5" />
          {t("RUNS.ALL_RUNS")}
        </Button>
      </div>
      {content()}
    </div>
  );
};
