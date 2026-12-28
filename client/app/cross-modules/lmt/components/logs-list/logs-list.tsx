import { AlertTriangle, Loader, RefreshCw } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { LogItem } from "./log-item";
import { InfiniteScroll } from "@/components/infinite-scroller";
import { useContext, useMemo } from "react";
import { LogsViewerContext } from "../logs-viewer";
import { useLogs } from "../../hooks/use-logs";
import { getRangeStartDate } from "../../utils";
import { LogsFilterToolbar } from "../logs-header/logs-filter-toolbar";
import { ILog } from "../../models/log.model";
import { useT } from "@seliseblocks/genesis-os";
// UI: New Data Available Indicator
const NewDataAvailableIndicator = ({ onBottomClick }: { onBottomClick: () => void }) => {
  const { t } = useT("os.lmt");
  return (
    <div
      className="absolute bottom-4 left-1/2 inline-flex h-9 -translate-x-1/2 cursor-pointer items-center justify-center whitespace-nowrap rounded-sm bg-primary px-4 py-2 text-sm font-medium text-primary-foreground ring-offset-background transition-colors hover:bg-primary/90 focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2 disabled:cursor-not-allowed disabled:opacity-50"
      onClick={(e) => {
        e.stopPropagation();
        onBottomClick();
      }}
    >
      {t("LOGS_LIST.NEW_LOGS_AVAILABLE")}
    </div>
  );
};
// UI: Loading Indicator for Older Data
const OldDataFetchingIndicator = () => (
  <div className="flex w-full items-center justify-center py-4">
    <Loader size={80} className="animate-spin text-gray-400" />
  </div>
);
const OldDataErrorIndicator = ({ onRetry }: { onRetry: () => void }) => {
  const { t } = useT("os.lmt");
  return (
    <div
      role="alert"
      className="flex w-full items-center justify-center gap-3 py-3 text-sm text-muted-foreground"
    >
      {t("LOGS_LIST.COULD_NOT_LOAD_OLDER_LOGS")}
      <Button size="sm" variant="outline" onClick={onRetry}>
        {t("LOGS_LIST.TRY_AGAIN")}
      </Button>
    </div>
  );
};
const getLogKey = (log: ILog) => log.id || undefined;
export const LogsList = () => {
  const { t } = useT("os.lmt");
  const { selectedService, selectedServiceNames, filter, pageSize, isServicesLoading, services } =
    useContext(LogsViewerContext);
  const { level, startDate, endDate, search, range } = filter || {
    level: "",
    startDate: "",
    endDate: "",
    search: "",
    range: "",
  };
  // Resolved once per preset change rather than on every render. Recomputing it live would
  // shift the window every minute, and each shift restarts the query -- wiping the loaded
  // rows and the scroll position mid-read. Pinning it means "the 30 minutes before you
  // chose this", with the poller appending anything newer.
  const rangeStartDate = useMemo(() => getRangeStartDate(range ?? ""), [range]);
  // serviceNames spans every selected service; serviceName stays the primary one so the
  // API keeps a single-collection fallback when nothing is narrowed.
  const serviceName = selectedService?.serviceName ?? "";
  const serviceNames = selectedServiceNames;
  const initialTimeStamp = useMemo(() => (endDate ? endDate : new Date().toISOString()), [endDate]);
  const { initialLogs, isLoading, hasError, retry, hasTopMore, fetchOldLogs, fetchNewLogs } = useLogs({
    serviceName,
    serviceNames,
    search: search,
    level,
    startDate: rangeStartDate ?? startDate,
    endDate: initialTimeStamp,
    pageSize,
  });
  const fetchNewLogsHandler = async (newest: ILog | null) => {
    // Only a pinned end stops the stream: streaming past the end of a closed window would
    // return logs the reader excluded. A window left open at the end -- the default view
    // included -- contains every log that arrives next, so it keeps tailing.
    if (search || level || endDate) return [];
    return await fetchNewLogs(newest ?? { timestamp: initialTimeStamp });
  };

  const noServices = services.length === 0;
  let view: "loadingServices" | "noServices" | "loadingLogs" | "error" | "logs" = "logs";
  if (isServicesLoading) view = "loadingServices";
  else if (noServices) view = "noServices";
  else if (isLoading) view = "loadingLogs";
  else if (hasError) view = "error";

  return (
    <Card className="relative">
      <CardHeader>
        <LogsFilterToolbar />
      </CardHeader>
      <CardContent className="h-[calc(100vh-340px)]">
        {view === "loadingServices" && (
          <div className="flex h-full items-center justify-center text-sm text-muted-foreground">
            {t("LOGS_LIST.LOADING_SERVICES")}
          </div>
        )}
        {view === "noServices" && (
          <div className="flex h-full items-center justify-center text-sm text-muted-foreground">
            {t("LOGS_LIST.NO_SERVICES_FOUND")}
          </div>
        )}
        {view === "loadingLogs" && (
          <div className="grid h-full w-full gap-2 overflow-hidden">
            {Array.from({ length: 20 }).map((_, index) => (
              <Skeleton key={index} className="h-12 w-full rounded-lg" />
            ))}
          </div>
        )}
        {view === "error" && (
          <div
            role="alert"
            className="flex h-full flex-col items-center justify-center gap-3 text-center text-sm text-muted-foreground"
          >
            <AlertTriangle className="h-7 w-7" />
            {t("LOGS_LIST.COULD_NOT_LOAD_LOGS")}
            <Button size="sm" onClick={retry}>
              <RefreshCw className="mr-2 h-4 w-4" />
              {t("LOGS_LIST.TRY_AGAIN")}
            </Button>
          </div>
        )}
        {view === "logs" && (
          <InfiniteScroll<ILog>
            // InfiniteScroll seeds its rows from initialData once, so changing the
            // queried collections needs a fresh instance to drop the previous logs.
            key={serviceNames.join("|")}
            loadingIndicator={<OldDataFetchingIndicator />}
            initialData={initialLogs}
            hasTopMore={hasTopMore}
            topFn={(item) => {
              if (!item) return Promise.resolve([]);
              return fetchOldLogs(item);
            }}
            pollingInterval={5000}
            pollingFn={fetchNewLogsHandler}
            getItemKey={getLogKey}
            topErrorIndicator={(onRetry) => <OldDataErrorIndicator onRetry={onRetry} />}
            renderItem={(log) => (
              // Keyed on the log's own identity rather than its position: polling prepends new
              // rows every few seconds, so an index-based key would hand a row's expanded stack
              // trace to whichever log later lands at that index.
              <div
                key={log.id || `${log.timestamp}-${log.spanId ?? ""}`}
                className="w-full cursor-default border-b border-border/60 px-3 py-2.5 text-sm text-muted-foreground last:border-b-0 hover:bg-muted/40"
              >
                <LogItem log={log} />
              </div>
            )}
            bottomIndicator={(cb) => <NewDataAvailableIndicator onBottomClick={cb} />}
          />
        )}
      </CardContent>
    </Card>
  );
};
