"use client";

import { useMemo } from "react";
import { Activity } from "lucide-react";
import { Bar, BarChart, CartesianGrid, XAxis, YAxis } from "recharts";

import {
  ChartConfig,
  ChartContainer,
  ChartLegend,
  ChartLegendContent,
  ChartTooltip,
  ChartTooltipContent,
} from "@/modules/data/components/ui-kits/chart/chart";
import SpinnerLoader from "@/modules/data/components/ui-kits/spinner-loader/spinner-loader";
import {
  IGraphLogFailureStat,
  IGraphLogRequestsOverTimeBucket,
} from "@/modules/data/data-gateway/models/graph-log-analytics";
import { DENIED_FAILURE_KINDS, failureKindLabel } from "@/modules/data/data-gateway/models/graph-log-history";
import { AnalyticsCard } from "@/modules/data/data-gateway/pages/graph-analytics/analytics-card";
import { formatBucketLabel } from "@/modules/data/data-gateway/pages/graph-analytics/graph-log-formatters";
import { OUTCOME_COLORS } from "@/modules/data/data-gateway/pages/graph-analytics/graph-outcome-colors";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";

const DATA_GATEWAY_ANALYTICS_MODULE = "data.gateway.analytics";

/**
 * A request the gateway refused on purpose, as opposed to an error response. Authentication,
 * authorization and explicit input validation are denials; malformed requests and GraphQL
 * document failures are errors. Keeping these apart is the point of this card, and a single
 * "failed" number hides which.
 *
 * The server applies the same rule when bucketing (GatewayFailureKind.IsDenial); this set only
 * sorts the per-reason detail lines into the right tile.
 */
// Status colours, not a categorical ramp: these are states, and each ships with its own label.
const CHART_CONFIG = {
  success: { get label() { return tStatic(DATA_GATEWAY_ANALYTICS_MODULE, "GRAPH_ACCESS_OUTCOMES_CARD.ALLOWS"); }, color: OUTCOME_COLORS.allows },
  denied: { get label() { return tStatic(DATA_GATEWAY_ANALYTICS_MODULE, "GRAPH_ACCESS_OUTCOMES_CARD.DENIES"); }, color: OUTCOME_COLORS.denies },
  errored: { get label() { return tStatic(DATA_GATEWAY_ANALYTICS_MODULE, "GRAPH_ACCESS_OUTCOMES_CARD.ERRORS"); }, color: OUTCOME_COLORS.errors },
} satisfies ChartConfig;

// A real non-zero outcome must remain visible even when a much larger successful-request segment
// drives the Y-axis into the hundreds or thousands. The tooltip continues to show the exact count;
// this minimum affects only the rendered height.
const MIN_VISIBLE_OUTCOME_BAR_SIZE = 4;

export const formatOutcomeShare = (count: number, total: number) => {
  if (total <= 0 || count <= 0) return "0%";
  return `${Math.round((count / total) * 1000) / 10}%`;
};

interface GraphAccessOutcomesCardProps {
  requestsOverTime?: IGraphLogRequestsOverTimeBucket[];
  failureStats: IGraphLogFailureStat[];
  granularity: string;
  isLoading: boolean;
  isError: boolean;
}

const Outcome = ({
  label,
  count,
  share,
  detail,
  color,
}: {
  label: string;
  count: number;
  share: string;
  detail: string;
  color: string;
}) => (
  <div className="flex min-w-[180px] flex-1 flex-col gap-1 rounded-sm border border-border/40 px-4 py-3">
    {/* The number wears the series colour, so the tiles double as the chart's legend. */}
    <span className="text-2xl font-semibold" style={{ color }}>
      {count}
    </span>
    <span className="text-xs text-muted-foreground">
      {label} · {share}
    </span>
    <span className="text-xs text-muted-foreground">{detail || "—"}</span>
  </div>
);

export const GraphAccessOutcomesCard = ({
  requestsOverTime,
  failureStats,
  granularity,
  isLoading,
  isError,
}: GraphAccessOutcomesCardProps) => {
  const { t, language } = useT(DATA_GATEWAY_ANALYTICS_MODULE);
  const chartData = useMemo(
    () =>
      (requestsOverTime ?? []).map((bucket) => ({
        ...bucket,
        label: formatBucketLabel(bucket.date, granularity, language),
      })),
    // The labels are dates in the UI language, so they follow it.
    [requestsOverTime, granularity, language],
  );

  const outcomes = useMemo(() => {
    // Totals come from the same buckets the chart plots, so the tiles can never disagree with it.
    const totals = (requestsOverTime ?? []).reduce(
      (running, bucket) => ({
        allowed: running.allowed + bucket.success,
        denied: running.denied + bucket.denied,
        errored: running.errored + bucket.errored,
      }),
      { allowed: 0, denied: 0, errored: 0 },
    );

    const describe = (stats: IGraphLogFailureStat[]) =>
      stats
        .map((stat) => `${stat.count} ${failureKindLabel(stat.failureKind).toLowerCase()}`)
        .join(" · ");

    return {
      ...totals,
      total: totals.allowed + totals.denied + totals.errored,
      deniedDetail: describe(
        failureStats.filter((stat) => DENIED_FAILURE_KINDS.has(stat.failureKind)),
      ),
      erroredDetail: describe(
        failureStats.filter((stat) => !DENIED_FAILURE_KINDS.has(stat.failureKind)),
      ),
    };
  }, [requestsOverTime, failureStats]);

  const share = (count: number) => formatOutcomeShare(count, outcomes.total);

  return (
    <AnalyticsCard
      icon={Activity}
      title={t("GRAPH_ACCESS_OUTCOMES_CARD.REQUESTS_OVER_TIME")}
      contentClassName="flex flex-col gap-5"
    >
      {isLoading && (
        <div className="flex h-48 items-center justify-center">
          <SpinnerLoader />
        </div>
      )}
      {!isLoading && isError && (
        <p className="text-sm text-destructive">{t("GRAPH_ACCESS_OUTCOMES_CARD.COULDN_T_LOAD_OUTCOMES_PLEASE_TRY")}</p>
      )}
      {!isLoading && !isError && outcomes.total === 0 && (
        <p className="text-sm text-muted-foreground">{t("GRAPH_ACCESS_OUTCOMES_CARD.NO_REQUESTS_IN_THIS_RANGE")}</p>
      )}
      {!isLoading && !isError && outcomes.total !== 0 && (
        <>
          <div className="flex flex-wrap gap-3">
            <Outcome
              label={t("GRAPH_ACCESS_OUTCOMES_CARD.ALLOWS")}
              count={outcomes.allowed}
              share={share(outcomes.allowed)}
              detail="served"
              color={OUTCOME_COLORS.allows}
            />
            <Outcome
              label={t("GRAPH_ACCESS_OUTCOMES_CARD.DENIES")}
              count={outcomes.denied}
              share={share(outcomes.denied)}
              detail={outcomes.deniedDetail}
              color={OUTCOME_COLORS.denies}
            />
            <Outcome
              label={t("GRAPH_ACCESS_OUTCOMES_CARD.ERRORS")}
              count={outcomes.errored}
              share={share(outcomes.errored)}
              detail={outcomes.erroredDetail}
              color={OUTCOME_COLORS.errors}
            />
          </div>

          <ChartContainer
            config={CHART_CONFIG}
            className="h-48 w-full"
            role="img"
            aria-label={t("GRAPH_ACCESS_OUTCOMES_CARD.ALLOWED_DENIED_AND_ERRORED_REQUESTS")}
          >
            <BarChart data={chartData}>
              <CartesianGrid vertical={false} />
              <XAxis
                dataKey="label"
                tickLine={false}
                axisLine={false}
                tickMargin={8}
                minTickGap={24}
              />
              <YAxis allowDecimals={false} tickLine={false} axisLine={false} />
              <ChartTooltip content={<ChartTooltipContent />} />
              <ChartLegend content={<ChartLegendContent />} />
              {(["success", "denied", "errored"] as const).map((key) => (
                <Bar
                  key={key}
                  dataKey={key}
                  name={CHART_CONFIG[key].label}
                  stackId="outcome"
                  fill={`var(--color-${key})`}
                  minPointSize={(_stackEnd, index) =>
                    chartData[index]?.[key] > 0 ? MIN_VISIBLE_OUTCOME_BAR_SIZE : 0
                  }
                  // A hairline of the card colour keeps stacked segments from bleeding together.
                  stroke="hsl(var(--card))"
                  strokeWidth={2}
                />
              ))}
            </BarChart>
          </ChartContainer>
        </>
      )}
    </AnalyticsCard>
  );
};
