"use client";

import { useEffect, useState } from "react";
import { differenceInCalendarDays, format, startOfDay, subDays } from "date-fns";
import { useSearchParams } from "react-router";

import { setBreadcrumbTitle } from "@/constants/breadcrumb-custom-title";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui-kits/tabs/tabs";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { Switch } from "@/components/ui-kits/switch/switch";
import { showErrorToast } from "@/hooks/use-toast";
import { DataGatewayPageBar } from "@/modules/data/data-gateway/components/page-bar";
import { useGetDataServiceConfiguration } from "@/modules/data/data-gateway/hooks/use-configuration";
import { useGraphLogAnalytics } from "@/modules/data/data-gateway/hooks/use-graph-log-analytics";
import { IDataSourceResponse } from "@/modules/data/data-gateway/models/data-service";
import { GraphLogGranularity } from "@/modules/data/data-gateway/models/graph-log-analytics";
import { GraphLogTransport } from "@/modules/data/data-gateway/models/graph-log-history";
import { isAnalyticsAccessible } from "@/modules/data/data-gateway/utils/analytics-access.util";
import { GraphAccessOutcomesCard } from "@/modules/data/data-gateway/pages/graph-analytics/graph-access-outcomes-card";
import { GraphCoverageCard } from "@/modules/data/data-gateway/pages/graph-analytics/graph-coverage-card";
import { GraphFailuresCard } from "@/modules/data/data-gateway/pages/graph-analytics/graph-failures-card";
import { GraphLatencyCard } from "@/modules/data/data-gateway/pages/graph-analytics/graph-latency-card";
import { GraphLogHistory } from "@/modules/data/data-gateway/pages/graph-analytics/graph-log-history";
import { AnalyticsDateRange, AnalyticsDateRangePicker } from "@/modules/data/data-gateway/pages/graph-analytics/analytics-date-range-picker";
import { BucketSizeControl, HOURLY_MAX_DAYS } from "@/modules/data/data-gateway/pages/graph-analytics/bucket-size-control";
import { GraphErrorRatesCard, GraphOperationsCard } from "@/modules/data/data-gateway/pages/graph-analytics/graph-operations-card";
import { GraphTimingCard } from "@/modules/data/data-gateway/pages/graph-analytics/graph-timing-card";
import { GraphTransferCard } from "@/modules/data/data-gateway/pages/graph-analytics/graph-transfer-card";
import { useT } from "@seliseblocks/genesis-os/i18n";

// The picker works in the browser's timezone, so the calendar date has to be formatted locally —
// toISOString() would roll a midnight selection back to the previous day east of UTC.
const toIsoDate = (date: Date) => format(date, "yyyy-MM-dd");

/** Tabs whose charts are bucketed over time — the only ones the bucket-size control applies to. */
const BUCKETED_TABS = new Set(["traffic", "performance", "reliability"]);
const ANALYTICS_TABS = new Set(["traffic", "performance", "reliability", "requests"]);

const ALL_TRANSPORTS = "all";

const isAnalyticsTab = (value: string | null): value is string =>
  value !== null && ANALYTICS_TABS.has(value);

export const GraphAnalytics = () => {
  const { t } = useT("data.gateway.analytics");
  const [searchParams, setSearchParams] = useSearchParams();
  const requestedTab = searchParams.get("tab");
  const tab = isAnalyticsTab(requestedTab) ? requestedTab : "traffic";

  useEffect(() => {
    setBreadcrumbTitle("/services/data-gateway", t("GRAPH_ANALYTICS_PAGE.DATA_GATEWAY"));
    setBreadcrumbTitle("/services/data-gateway/analytics", t("GRAPH_ANALYTICS_PAGE.ANALYTICS"));
  }, [t]);

  // Keep even the default tab explicit in the URL, and repair stale/invalid tab links without
  // adding a redundant browser-history entry.
  useEffect(() => {
    if (isAnalyticsTab(requestedTab)) return;

    setSearchParams(
      (current) => {
        const next = new URLSearchParams(current);
        next.set("tab", "traffic");
        return next;
      },
      { replace: true },
    );
  }, [requestedTab, setSearchParams]);

  const [dateRange, setDateRange] = useState<AnalyticsDateRange>(() => {
    const today = startOfDay(new Date());
    return { from: subDays(today, 6), to: today };
  });
  const [granularity, setGranularity] = useState<GraphLogGranularity>("daily");
  const rangeDays = differenceInCalendarDays(dateRange.to, dateRange.from) + 1;
  const isHourlyAllowed = rangeDays <= HOURLY_MAX_DAYS;

  // A long range cut into hours is thousands of points no one can read, so step down to daily.
  const handleDateRangeChange = (next: AnalyticsDateRange) => {
    setDateRange(next);
    if (differenceInCalendarDays(next.to, next.from) + 1 > HOURLY_MAX_DAYS) {
      setGranularity((current) => (current === "hourly" ? "daily" : current));
    }
  };
  const [includeBlocksConsole, setIncludeBlocksConsole] = useState(false);
  const [transport, setTransport] = useState<GraphLogTransport | typeof ALL_TRANSPORTS>(
    ALL_TRANSPORTS,
  );
  const { data: configurationData, isLoading: isConfigurationLoading } =
    useGetDataServiceConfiguration();
  const configuration = configurationData?.data as IDataSourceResponse | undefined;
  const hasAnalyticsAccess = Boolean(
    configuration && isAnalyticsAccessible(configuration.analyticsConfiguration),
  );

  const handleTabChange = (nextTab: string) => {
    if (!isAnalyticsTab(nextTab)) return;

    setSearchParams((current) => {
      const next = new URLSearchParams(current);
      next.set("tab", nextTab);
      return next;
    });
  };

  const from = toIsoDate(dateRange.from);
  const to = toIsoDate(dateRange.to);
  // Date#getTimezoneOffset is UTC-minus-local; the API uses the conventional local-minus-UTC.
  const utcOffsetMinutes = -dateRange.from.getTimezoneOffset();

  // One query for every analytics tab: they are all views of the same range.
  const { data, isLoading, isError, error } = useGraphLogAnalytics(
    from,
    to,
    granularity,
    utcOffsetMinutes,
    includeBlocksConsole,
    !isConfigurationLoading && hasAnalyticsAccess,
    transport === ALL_TRANSPORTS ? undefined : transport,
  );
  const analytics = data?.data;

  useEffect(() => {
    if (isError) {
      showErrorToast({
        title: t("GRAPH_ANALYTICS_PAGE.COULDN_T_LOAD_ANALYTICS"),
        errors: [
          error instanceof Error ? error.message : t("GRAPH_ANALYTICS_PAGE.SOMETHING_WENT_WRONG_PLEASE_TRY_AGAIN"),
        ],
      });
    }
  }, [isError, error, t]);

  const operationStats = analytics?.operationStats ?? [];

  return (
    <div className="flex flex-col gap-4">
      <DataGatewayPageBar />

      <div className="relative">
        <div
          className={
            !isConfigurationLoading && !hasAnalyticsAccess
              ? "pointer-events-none select-none blur-xs"
              : undefined
          }
          aria-hidden={!isConfigurationLoading && !hasAnalyticsAccess}
        >
          <Tabs value={tab} onValueChange={handleTabChange} className="flex flex-col gap-4">
            {/* Both range controls sit with the tabs they filter — one range, one bucket size, every tab. */}
            <div className="flex flex-wrap items-center justify-between gap-3">
              <TabsList>
                <TabsTrigger value="traffic">{t("GRAPH_ANALYTICS_PAGE.TRAFFIC")}</TabsTrigger>
                <TabsTrigger value="performance">{t("GRAPH_ANALYTICS_PAGE.PERFORMANCE")}</TabsTrigger>
                <TabsTrigger value="reliability">{t("GRAPH_ANALYTICS_PAGE.RELIABILITY")}</TabsTrigger>
                <TabsTrigger value="requests">{t("GRAPH_ANALYTICS_PAGE.REQUESTS")}</TabsTrigger>
              </TabsList>

              <div className="flex flex-wrap items-center gap-2">
                <label className="flex h-8 items-center gap-2 rounded-md border border-border/40 px-3 text-xs text-muted-foreground">
                  <Switch
                    size="sm"
                    checked={includeBlocksConsole}
                    onCheckedChange={setIncludeBlocksConsole}
                    aria-label={t("GRAPH_ANALYTICS_PAGE.INCLUDE_PLAYGROUND_OPERATIONS")}
                  />
                  {t("GRAPH_ANALYTICS_PAGE.INCLUDE_PLAYGROUND_OPERATIONS")}
                </label>
                {/* The request log has its own Transport filter, so this one only feeds the analytics. */}
                {tab !== "requests" && (
                  <Select
                    value={transport}
                    onValueChange={(value) =>
                      setTransport(value as GraphLogTransport | typeof ALL_TRANSPORTS)
                    }
                  >
                    <SelectTrigger
                      className="h-8 w-[140px] text-xs"
                      aria-label={t("GRAPH_ANALYTICS_PAGE.TRANSPORT")}
                    >
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value={ALL_TRANSPORTS}>
                        {t("GRAPH_ANALYTICS_PAGE.ALL_TRANSPORTS")}
                      </SelectItem>
                      <SelectItem value="rest">{t("GRAPH_ANALYTICS_PAGE.REST")}</SelectItem>
                      <SelectItem value="graphql">{t("GRAPH_ANALYTICS_PAGE.GRAPHQL")}</SelectItem>
                    </SelectContent>
                  </Select>
                )}
                {/* Requests has no time series, so a bucket size would be a dead control there. */}
                {BUCKETED_TABS.has(tab) && (
                  <BucketSizeControl
                    value={granularity}
                    onChange={setGranularity}
                    isHourlyAllowed={isHourlyAllowed}
                  />
                )}
                <AnalyticsDateRangePicker value={dateRange} onChange={handleDateRangeChange} />
              </div>
            </div>

            {/* Introspection stays excluded from aggregate analytics even when console operations
            are included. The request log remains the place to inspect those individual calls. */}
            {tab !== "requests" && (
              <p className="text-xs text-muted-foreground">
                {t("GRAPH_ANALYTICS_PAGE.SCHEMA_INTROSPECTION_REQUESTS_ARE")}
              </p>
            )}

            <TabsContent value="traffic" className="flex flex-col gap-4">
              <GraphAccessOutcomesCard
                requestsOverTime={analytics?.requestsOverTime}
                failureStats={analytics?.failureStats ?? []}
                granularity={granularity}
                isLoading={isLoading}
                isError={isError}
              />
              <GraphOperationsCard operationStats={operationStats} isError={isError} />
              <GraphCoverageCard
                schemaCoverage={analytics?.schemaCoverage ?? []}
                isLoading={isLoading}
                isError={isError}
              />
            </TabsContent>

            <TabsContent value="performance" className="flex flex-col gap-4">
              <GraphLatencyCard
                latency={analytics?.latency}
                latencyOverTime={analytics?.latencyOverTime}
                granularity={granularity}
                isLoading={isLoading}
                isError={isError}
              />
              <GraphTimingCard timing={analytics?.timing} isLoading={isLoading} isError={isError} />
              <GraphTransferCard
                throughput={analytics?.throughput}
                throughputOverTime={analytics?.throughputOverTime}
                granularity={granularity}
                operationStats={operationStats}
                isLoading={isLoading}
                isError={isError}
              />
            </TabsContent>

            <TabsContent value="reliability" className="flex flex-col gap-4">
              <GraphFailuresCard
                failureStats={analytics?.failureStats ?? []}
                failureHotspots={analytics?.failureHotspots ?? []}
                isLoading={isLoading}
                isError={isError}
              />
              <GraphErrorRatesCard operationStats={operationStats} isError={isError} />
            </TabsContent>

            <TabsContent value="requests">
              <GraphLogHistory
                from={from}
                to={to}
                utcOffsetMinutes={utcOffsetMinutes}
                includeBlocksConsole={includeBlocksConsole}
              />
            </TabsContent>
          </Tabs>
        </div>

        {!isConfigurationLoading && !hasAnalyticsAccess && (
          <div className="absolute inset-0 z-10 flex items-center justify-center p-6">
            <div className="max-w-lg rounded-sm border border-border/40 bg-card/95 p-6 text-center shadow-xl backdrop-blur-md">
              <h2 className="text-base font-semibold text-foreground">
                {t("GRAPH_ANALYTICS_PAGE.ANALYTICS_ACCESS_UNAVAILABLE")}
              </h2>
              <p className="mt-2 text-sm text-muted-foreground">
                {t("GRAPH_ANALYTICS_PAGE.ANALYTICS_IS_NOT_AVAILABLE_FOR_THIS")}
              </p>
            </div>
          </div>
        )}
      </div>
    </div>
  );
};
