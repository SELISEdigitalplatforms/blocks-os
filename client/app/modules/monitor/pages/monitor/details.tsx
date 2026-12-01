"use client";
import { BackIconButton } from "@/modules/monitor/components/common/back-buttons";
import { MonitorPageHeader, SectionHeader } from "@/modules/monitor/components/common/page-header";
import { Button } from "@/components/ui-kits/button/button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import AlertAction from "@/modules/monitor/components/alert/alert-action";
import {
  isManagedByBlocks,
  resolveMonitorSourceType,
} from "@/modules/monitor/components/alert-recipients/alert-recipients.utils";
import IncidentList from "@/modules/monitor/components/incident/incident-list";
import MonitorCard from "@/modules/monitor/components/monitor/details/monitor-card";
import {
  LoadingListSkelton,
  MonitorCardSkeleton,
  ResponseSkeletonLoader,
} from "@/modules/monitor/components/monitor/details/monitor-details-skeletons";
import ResponseTime from "@/modules/monitor/components/monitor/details/response-time";
import { EditSingleMonitorForm } from "@/modules/monitor/components/monitor/form/edit-monitor-form";
import { MonitorModal } from "@/modules/monitor/components/monitor/modal/monitor-modal";
import { ExportReportDialog } from "@/modules/monitor/components/monitor/export/export-report-dialog";
import {
  useGetMonitorById,
  useGetMonitorDetails,
  useGetMonitorDownTime,
} from "@/modules/monitor/hooks/use-alerts";
import { useNow } from "@/modules/monitor/hooks/use-now";
import { IMonitorSummary } from "@/modules/monitor/models/alerts.model";
import { formatUptime, observedWindowMs } from "@/modules/monitor/utils/uptime.util";
import { useMonitorPath } from "@/modules/monitor/hooks/use-monitor-path";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { ArrowLeft, Download, EllipsisVertical, Settings } from "lucide-react";
import { useState } from "react";
import { useNavigate, useParams } from "react-router";
import { useT } from "@seliseblocks/genesis-os/i18n";

/** How often the page refreshes the monitor's status, its uptime figures and the chart. */
export const DETAILS_POLL_MS = 10_000;

interface MonitorSummaryProps {
  data: IMonitorSummary[];
  status: boolean;
  /** The last up/down change. Null until the monitor has had an incident. */
  lastIncidentAt: string | null | undefined;
  createdAt: string;
  /**
   * When the range figures were fetched. The server counts an open outage up to that moment, so
   * the uptime cards are worked out as of then and change only when a poll brings new figures.
   */
  asOf: number;
  /**
   * Whether the monitor is running. Typed plain `boolean` on purpose: the API model declares
   * `isActive` as the literal `true`, so a `=== false` comparison against it directly would be a
   * no-overlap error. The call site resolves it with `?? true`, which also gives C4's default --
   * unexpected data reads as active, never as a false "Paused".
   */
  isActive: boolean;
}

const MonitorDetailsSkeleton = () => {
  return (
    <div className="flex flex-col gap-6">
      <Skeleton className="h-8 w-64 rounded-lg" />
      <div className="frost-card grid grid-cols-2 gap-4 p-5 lg:grid-cols-4">
        <Skeleton className="h-16 rounded-lg" />
        <Skeleton className="h-16 rounded-lg" />
        <Skeleton className="h-16 rounded-lg" />
        <Skeleton className="h-16 rounded-lg" />
      </div>
      <div className="flex flex-wrap items-start gap-6">
        <div className="frost-card min-w-0 flex-[999_1_560px] px-5 pb-5 pt-4">
          <ResponseSkeletonLoader />
          <LoadingListSkelton length={5} />
        </div>
        <div className="min-w-0 flex-[1_1_340px]">
          <MonitorCardSkeleton />
        </div>
      </div>
    </div>
  );
};
export const formatDuration = (ms: number) => {
  const days = Math.floor(ms / (24 * 60 * 60 * 1000));
  ms %= 24 * 60 * 60 * 1000;
  const hours = Math.floor(ms / (60 * 60 * 1000));
  ms %= 60 * 60 * 1000;
  const minutes = Math.floor(ms / (60 * 1000));
  ms %= 60 * 1000;
  const seconds = Math.floor(ms / 1000);

  if (days > 0) {
    const hoursStr = hours > 0 ? ` ${hours}h` : "";
    return `${days}d${hoursStr}`;
  }
  if (hours > 0) {
    const minutesStr = minutes > 0 ? ` ${minutes}m` : "";
    return `${hours}h${minutesStr}`;
  }
  if (minutes > 0) {
    const secondsStr = seconds > 0 ? ` ${seconds}s` : "";
    return `${minutes}m${secondsStr}`;
  }
  return `${seconds}s`;
};

/**
 * When the current up/down state began: the last status change, or the monitor's creation when it
 * has never had one. `lastIncidentAt` is nullable, and C#'s `DateTime.MinValue` (year 1, or year 0
 * after a positive UTC offset) also means "never". Null when neither date is usable.
 */
const statusSince = (
  lastIncidentAt: string | null | undefined,
  createdAt: string,
): number | null => {
  const last = lastIncidentAt ? new Date(lastIncidentAt) : null;
  if (last && !Number.isNaN(last.getTime()) && last.getUTCFullYear() > 1) return last.getTime();
  const created = new Date(createdAt).getTime();
  return Number.isNaN(created) ? null : created;
};

const MonitorSummary = ({
  data,
  status,
  lastIncidentAt,
  createdAt,
  asOf,
  isActive,
}: MonitorSummaryProps) => {
  const { t } = useT("monitor.monitors");
  const toMilliseconds = (value: string): number =>
    Number.parseInt(value, 10) * 24 * 60 * 60 * 1000;
  // Ticks, so "Currently up for ..." keeps counting while the page is open. Only that line: the
  // uptime cards use `asOf`, or they would drift between polls against downtime fetched earlier.
  const now = useNow(1000);

  // No usable date reads as 0s rather than "NaNs".
  const since = statusSince(lastIncidentAt, createdAt) ?? now;
  const statusDuration = formatDuration(Math.max(0, now - since));

  return (
    <div className="frost-card grid grid-cols-1 py-1 sm:grid-cols-2 lg:grid-cols-4">
      {data.map((item, index) => {
        if (item.type === "status") {
          // Paused monitors are not being checked, so up/down says nothing true about them.
          // Everything that encodes health here -- the dot, the text colour, the status word
          // and the "Currently up for ..." line -- drops out together rather than leaving a
          // green tile that also says "Paused".
          const isPaused = isActive === false;
          let health: "paused" | "up" | "down" = "down";
          if (isPaused) health = "paused";
          else if (status) health = "up";

          return (
            <div
              key={`status-${index}`} //nosonar
              data-health={health}
              className="flex flex-col gap-1.5 px-5 py-3.5"
            >
              <p className="text-xs font-medium text-muted-foreground">
                {t("MONITOR_DETAILS_PAGE.CURRENT_STATUS")}
              </p>
              {isPaused ? (
                <span className="inline-flex w-fit items-center gap-1.5 rounded-full bg-surface-warm px-2.5 py-1 text-[11px] font-medium text-muted-foreground">
                  <span aria-hidden="true" className="h-1.5 w-1.5 rounded-full bg-current" />
                  {t("MONITOR_DETAILS_PAGE.PAUSED")}
                </span>
              ) : (
                <>
                  <span
                    className={`inline-flex items-center gap-2 text-xl font-semibold capitalize ${
                      status ? "text-success-ink" : "text-danger-ink"
                    }`}
                  >
                    <span aria-hidden="true" className="h-2 w-2 rounded-full bg-current" />
                    {status
                      ? t("MONITOR_DETAILS_PAGE.STATUS_UP")
                      : t("MONITOR_DETAILS_PAGE.STATUS_DOWN")}
                  </span>
                  <span className="text-xs text-muted-foreground tabular-nums">
                    {status
                      ? t("MONITOR_DETAILS_PAGE.CURRENTLY_UP_FOR", { duration: statusDuration })
                      : t("MONITOR_DETAILS_PAGE.CURRENTLY_DOWN_FOR", {
                          duration: statusDuration,
                        })}
                  </span>
                </>
              )}
            </div>
          );
        }

        // A monitor younger than the range has been observed for its whole life in every range,
        // so 7, 30 and 365 days read the same until it outgrows them.
        const observedMs = observedWindowMs(toMilliseconds(item.range!), asOf, createdAt);
        const uptimePercentage = formatUptime(observedMs, item.totalDurationMs!);

        return (
          <div key={item.range} className="flex flex-col gap-1.5 px-5 py-3.5">
            <p className="text-xs font-medium text-muted-foreground">
              {t("MONITOR_DETAILS_PAGE.LAST_DAYS", {
                count: Number.parseInt(item.range ?? "0", 10),
              })}
            </p>
            <span className="text-xl font-semibold text-high-emphasis tabular-nums">
              {uptimePercentage}%
            </span>
            <span className="text-xs text-muted-foreground tabular-nums">
              {t("MONITOR_DETAILS_PAGE.INCIDENTS_DOWN", {
                count: item.incidentCount ?? 0,
                duration: formatDuration(item.totalDurationMs!),
              })}
            </span>
          </div>
        );
      })}
    </div>
  );
};

const MonitorDetailsPage = () => {
  const { t } = useT("monitor.monitors");
  const navigate = useNavigate();
  const scoped = useMonitorPath();
  const { id } = useParams();
  const projectKey = useProjectStore()?.selectedProject?.tenantId || "";

  const [open, setOpen] = useState(false);
  const [exportOpen, setExportOpen] = useState(false);
  const [timeRange, setTimeRange] = useState("1h");

  const monitorId = id || "";

  // Status, the 7/30/365-day cards and the chart all poll together.
  const { data: monitorData, isLoading: isMonitorLoading } = useGetMonitorById(monitorId, {
    refetchInterval: DETAILS_POLL_MS,
  });
  const request = monitorData?.data?.monitorConfigurationType === 0;
  const interval = monitorData?.data?.intervalInSeconds || 0;
  const {
    data,
    isLoading,
    dataUpdatedAt: detailsUpdatedAt,
  } = useGetMonitorDetails(monitorId, { refetchInterval: DETAILS_POLL_MS });
  // The API returns `effectiveMonitorSourceType` / `monitorSourceType`, never `monitorSourceTypes`.
  const monitorSourceType = resolveMonitorSourceType(monitorData?.data);
  const {
    data: rtData,
    isLoading: isRTLoading,
    dataUpdatedAt: rtUpdatedAt,
  } = useGetMonitorDownTime({
    monitorId,
    timeRange,
    interval,
    refetchInterval: DETAILS_POLL_MS,
  });

  const gracePeriod = monitorData?.data?.gracePeriodInSeconds;
  const intervalInSeconds = monitorData?.data?.intervalInSeconds;
  const requestTimeout = monitorData?.data?.timeoutInSeconds;
  const timePeriod = request ? requestTimeout : gracePeriod;

  if (isLoading || isMonitorLoading || isRTLoading) {
    return <MonitorDetailsSkeleton />;
  }

  // Add the status card to the beginning of the array
  const summaryData: IMonitorSummary[] = [
    {
      type: "status",
      status: monitorData?.data?.currentStatus ? "up" : "down", // Use your actual status field from API
      statusDuration: data?.statusDuration || "0h", // Use your actual duration field from API
    },
    ...(data?.dateRangeSummary || []),
  ];

  const monitorUrl = monitorData?.data?.url;

  return (
    <div className="flex flex-col gap-[22px]">
      <MonitorPageHeader
        leading={
          <BackIconButton
            data-testid="back-button"
            icon={<ArrowLeft aria-hidden="true" className="h-5 w-5" />}
            onClick={() => navigate(-1)}
            className="mt-0.5 h-8 w-8 shrink-0 rounded-lg"
          />
        }
        title={monitorData?.data?.name}
        titleClassName="break-all"
        description={
          monitorUrl ? <span className="break-all font-mono text-xs">{monitorUrl}</span> : undefined
        }
        actions={
          <>
            {/* Read-only, so offered on Blocks-managed monitors too, which hide Configure below. */}
            <Button
              variant="outline"
              size="sm"
              data-testid="export-report-button"
              aria-label={t("EXPORT_REPORT.BUTTON")}
              onClick={() => setExportOpen(true)}
              className="gap-1.5"
            >
              <Download aria-hidden="true" className="h-4 w-4" />
              <span className="hidden sm:inline">{t("EXPORT_REPORT.BUTTON")}</span>
            </Button>
            {/* Blocks-managed monitors (Infrastructure, Blocks services) cannot be changed (Rollbar #420/#1945). */}
            {!isManagedByBlocks(monitorSourceType) && (
              <>
                <Button
                  variant="outline"
                  size="sm"
                  className="gap-1.5"
                  onClick={() => setOpen((open) => !open)}
                >
                  <Settings aria-hidden="true" className="h-4 w-4" />
                  {t("MONITOR_DETAILS_PAGE.CONFIGURE")}
                </Button>
                <AlertAction
                  monitorId={monitorId as string}
                  isActive={monitorData?.data?.isActive ?? false}
                  name={monitorData?.data?.name || ""}
                  request={request}
                  projectKey={projectKey}
                  monitorSourceType={monitorSourceType}
                >
                  <Button
                    variant="outline"
                    size="icon"
                    className="h-9 w-9"
                    aria-label={t("common:ACTIONS")}
                  >
                    <EllipsisVertical aria-hidden="true" className="h-4 w-4" />
                  </Button>
                </AlertAction>
              </>
            )}
          </>
        }
      />
      <ExportReportDialog
        open={exportOpen}
        onOpenChange={setExportOpen}
        scope={{ kind: "monitor", monitorId, name: monitorData?.data?.name || monitorId }}
      />

      <MonitorSummary
        data={summaryData}
        status={monitorData?.data?.currentStatus ?? false}
        // `?? true`, not `?? false`: unexpected data must read as active (C4). The
        // AlertAction call above deliberately keeps `?? false` -- it sends `!isActive`, so
        // that default offers to activate rather than to pause a possibly-running monitor.
        isActive={monitorData?.data?.isActive ?? true}
        lastIncidentAt={monitorData?.data?.lastIncidentAt}
        createdAt={monitorData?.data?.createdDate as string}
        asOf={detailsUpdatedAt}
      />

      <div className="flex flex-wrap items-start gap-6">
        {/* Main column: the status chart, then the incident log. */}
        <div className="flex min-w-0 flex-[999_1_560px] flex-col gap-6">
          <ResponseTime
            request={request}
            interval={intervalInSeconds || 30}
            timeout={timePeriod || 60}
            data={rtData?.data || []}
            timeRange={timeRange}
            setTimeRange={setTimeRange}
            currentStatus={monitorData?.data?.currentStatus || false}
            createdAt={monitorData?.data?.createdDate}
            now={rtUpdatedAt}
            // Same `?? true` default as the status card: the chart must not assert a current
            // up/down state while the page is showing "Paused".
            isActive={monitorData?.data?.isActive ?? true}
          />

          <section
            aria-labelledby="monitor-incidents-heading"
            className="frost-card min-w-0 overflow-hidden"
          >
            <SectionHeader
              id="monitor-incidents-heading"
              title={t("MONITOR_DETAILS_PAGE.LATEST_INCIDENTS")}
            >
              {data?.monitorIncidents && data.monitorIncidents.length > 4 && (
                <Button
                  variant="outline"
                  size="xs"
                  className="h-[30px] rounded-lg px-3 text-[13px] font-semibold"
                  onClick={() => navigate(scoped(`monitor/incidents/${monitorId}`))}
                >
                  {t("MONITOR_DETAILS_PAGE.VIEW_ALL_INCIDENTS")}
                </Button>
              )}
            </SectionHeader>
            <IncidentList
              data={data?.monitorIncidents || []}
              showLastStatus={request}
              isLoading={isLoading || isMonitorLoading || isRTLoading}
            />
          </section>
        </div>

        {/* Side column: what is being checked and who hears about it. */}
        <aside className="flex min-w-0 flex-[1_1_340px] flex-col gap-6">
          <MonitorCard
            repoName={monitorData?.data?.repoName}
            externalServiceName={monitorData?.data?.externalServiceName}
            url={monitorData?.data?.url || ""}
            request={request}
            emails={monitorData?.data?.emails || []}
            monitorSourceType={monitorSourceType}
            alertRecipientsPath={scoped("alert-recipients")}
          />
        </aside>
      </div>

      <MonitorModal open={open} onOpenChange={setOpen} itemId={monitorId}>
        <EditSingleMonitorForm itemId={monitorId} onSuccess={() => setOpen(false)} />
      </MonitorModal>
    </div>
  );
};

export default MonitorDetailsPage;
