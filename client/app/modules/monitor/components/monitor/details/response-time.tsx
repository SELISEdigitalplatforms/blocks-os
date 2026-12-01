import React, { useId, useMemo } from "react";
import {
  SectionHeader,
  segmentedItemClass,
  segmentedTrackClass,
} from "@/modules/monitor/components/common/page-header";
import {
  AreaChart,
  Area,
  CartesianGrid,
  Tooltip,
  XAxis,
  YAxis,
  ReferenceLine,
  ResponsiveContainer,
} from "recharts";
import { formatDuration } from "@seliseblocks/genesis-os/utils";
import { formatUptime, observedWindowMs } from "@/modules/monitor/utils/uptime.util";
import { useT } from "@seliseblocks/genesis-os/i18n";

type DowntimeLog = {
  startTime: string;
  endTime: string | null;
  downtimeDurationSeconds: number | null;
};

type ResponseTimeProps = {
  interval: number;
  timeout: number;
  data: DowntimeLog[] | null | undefined;
  timeRange: string;
  setTimeRange: (value: string) => void;
  currentStatus: boolean;
  /**
   * Whether the monitor is still being checked. A paused monitor has no current health, so the
   * chart stops at its last real observation instead of asserting an up/down state at "now".
   * Defaults to true so existing callers are unaffected.
   */
  isActive?: boolean;
  request: boolean;
  /**
   * When the monitor was created. Time before it is not part of the window: it is neither plotted
   * nor counted toward uptime. Without it the whole window is used.
   */
  createdAt?: string | null;
  /**
   * The end of the window: when `data` was fetched. The window, an open outage and uptime are all
   * worked out as of then, so they agree with the data and change only when a poll brings new data.
   */
  now: number;
};

type ChartPoint = {
  ts: number;
  status: number;
  // optional meta for tooltip
  startTime?: number;
  endTime?: number;
  duration?: number;
};

/** Token colours for the chart (recharts takes colour strings, so the CSS variables go in raw). */
const CHART = {
  line: "hsl(var(--primary))",
  grid: "hsl(var(--border))",
  axis: "hsl(var(--muted-foreground))",
};

/** The time-range options, in order, with the visible short label and the spoken long one. */
const RANGE_OPTIONS = [
  { value: "1h", short: "1h", labelKey: "RESPONSE_TIME.RANGE_1H" },
  { value: "3h", short: "3h", labelKey: "RESPONSE_TIME.RANGE_3H" },
  { value: "6h", short: "6h", labelKey: "RESPONSE_TIME.RANGE_6H" },
  { value: "12h", short: "12h", labelKey: "RESPONSE_TIME.RANGE_12H" },
  { value: "24h", short: "24h", labelKey: "RESPONSE_TIME.RANGE_24H" },
] as const;

const TIME_RANGES: Record<string, number> = {
  "1h": 60 * 60 * 1000,
  "3h": 3 * 60 * 60 * 1000,
  "6h": 6 * 60 * 60 * 1000,
  "12h": 12 * 60 * 60 * 1000,
  "24h": 24 * 60 * 60 * 1000,
};

const CustomTooltip = ({
  active,
  payload,
}: {
  active?: boolean;
  payload?: { payload: ChartPoint }[];
}) => {
  const { t } = useT("monitor.monitors");
  if (!active || !payload?.length) return null;
  const d: ChartPoint = payload[0]?.payload;
  return (
    <div className="min-w-[150px] rounded-lg bg-foreground px-3 py-2 text-xs leading-relaxed text-background shadow-md">
      <div className="font-semibold opacity-75">{new Date(d.ts).toLocaleString()}</div>
      <div className="flex items-center gap-1.5 font-semibold">
        <span
          aria-hidden="true"
          className={`h-2 w-2 rounded-full ${d.status === 1 ? "bg-forest" : "bg-rose"}`}
        />
        {d.status === 1 ? t("RESPONSE_TIME.UP") : t("RESPONSE_TIME.DOWN")}
      </div>
      {d.duration !== undefined && (
        <div className="tabular-nums opacity-90">
          {t("RESPONSE_TIME.DURATION", { duration: formatDuration(d.duration * 1000) })}
        </div>
      )}
    </div>
  );
};

type RelevantDowntime = {
  start: number;
  end: number;
};

const processDowntimePoints = (
  relevant: RelevantDowntime[],
  rangeStart: number,
  now: number,
  isActive: boolean,
  pts: ChartPoint[],
) => {
  for (const d of relevant) {
    const s = Math.max(d.start, rangeStart);
    const e = Math.min(d.end, now);

    // push one tick immediately before downtime to keep step visual (if within range)
    if (s - 1 >= rangeStart) pts.push({ ts: s - 1, status: 1 });

    // downtime start
    pts.push({
      ts: s,
      status: 0,
      startTime: s,
      endTime: e,
      duration: Math.round((e - s) / 1000),
    });

    // downtime end. An unresolved incident normalises its end to `now` above, so while paused
    // this point would assert "currently down" just as the synthetic final point would -- the
    // guard has to cover both. The incident's start is still plotted, so the chart shows it
    // went down and then observation stopped.
    if (isActive || e < now) {
      pts.push({
        ts: e,
        status: 0,
        startTime: s,
        endTime: e,
        duration: Math.round((e - s) / 1000),
      });
    }

    // push one tick immediately after downtime to transition back to UP
    if (e + 1 <= now) pts.push({ ts: e + 1, status: 1 });
  }
};

const ResponseTime = ({
  data: downtimes,
  timeRange,
  setTimeRange,
  interval,
  timeout,
  currentStatus,
  isActive = true,
  request,
  createdAt,
  now,
}: ResponseTimeProps) => {
  const { t } = useT("monitor.monitors");
  // Unique per instance: the gradient is referenced by id, and the heading labels the section.
  const uid = useId();
  const headingId = `status-overview-${uid}`;
  const gradientId = `status-fade-${uid.replace(/[^a-zA-Z0-9_-]/g, "")}`;
  const windowMs = TIME_RANGES[timeRange] ?? TIME_RANGES["1h"];
  const rangeStart = now - windowMs;
  // Where observation starts: the window start, or the monitor's creation if that is later.
  const observedStart = now - observedWindowMs(windowMs, now, createdAt);

  // metrics
  const metrics = useMemo(() => {
    let totalDowntime = 0;
    let downtimeCount = 0;

    if (!downtimes || !Array.isArray(downtimes) || downtimes.length === 0) {
      return {
        uptimePercentage: "100.00",
        totalDowntime: "0s",
        downtimeCount: 0,
      };
    }

    for (const log of downtimes) {
      const s = new Date(log.startTime).getTime();
      const e = log.endTime ? new Date(log.endTime).getTime() : now;

      if (e < observedStart || s > now) continue;

      const cs = Math.max(s, observedStart);
      const ce = Math.min(e, now);

      totalDowntime += Math.max(0, ce - cs);
      downtimeCount++;
    }

    return {
      uptimePercentage: formatUptime(now - observedStart, totalDowntime),
      totalDowntime: formatDuration(totalDowntime),
      downtimeCount,
    };
  }, [downtimes, observedStart, now]);

  // build chart data (strict linear timeline, stepAfter semantics via step-like points)
  const chartData: ChartPoint[] = useMemo(() => {
    const pts: ChartPoint[] = [];

    // start edge: assume UP where observation starts (corrected by downtimes if they overlap).
    // The axis still spans the whole window; before the monitor existed nothing is drawn.
    pts.push({ ts: observedStart, status: 1 });

    if (downtimes && Array.isArray(downtimes) && downtimes.length > 0) {
      // normalize and clip downtimes to range
      const relevant = downtimes
        .map((d) => ({
          start: new Date(d.startTime).getTime(),
          end: d.endTime ? new Date(d.endTime).getTime() : now,
        }))
        .filter((d) => d.end >= observedStart && d.start <= now)
        .sort((a, b) => a.start - b.start);

      processDowntimePoints(relevant, observedStart, now, isActive, pts);
    }

    // final point at now -- skipped while paused: nothing is being checked, so plotting a
    // current up/down here would contradict the Paused badge on the same page.
    if (isActive) pts.push({ ts: now, status: currentStatus ? 1 : 0 });

    // dedupe by timestamp keeping last pushed (so transitions behave correctly)
    const map = new Map<number, ChartPoint>();
    for (const p of pts) map.set(p.ts, p);
    return Array.from(map.values()).sort((a, b) => a.ts - b.ts);
  }, [downtimes, observedStart, now, currentStatus, isActive]);

  return (
    <section aria-labelledby={headingId} className="frost-card min-w-0 overflow-hidden">
      <SectionHeader id={headingId} title={t("RESPONSE_TIME.STATUS_OVERVIEW")}>
        <div
          role="group"
          aria-label={t("RESPONSE_TIME.TIME_RANGE")}
          className={segmentedTrackClass}
        >
          {RANGE_OPTIONS.map((option) => (
            <button
              key={option.value}
              type="button"
              aria-pressed={timeRange === option.value}
              aria-label={t(option.labelKey)}
              title={t(option.labelKey)}
              className={`${segmentedItemClass} font-mono text-xs`}
              onClick={() => setTimeRange(option.value)}
            >
              {option.short}
            </button>
          ))}
        </div>
      </SectionHeader>

      <div className="flex flex-col gap-4 px-5 pb-5 pt-4">
        <dl className="flex flex-wrap gap-x-6 gap-y-1 text-xs">
          <div className="flex items-baseline gap-2">
            <dt className="text-muted-foreground">{t("RESPONSE_TIME.MONITOR_INTERVAL")}</dt>
            <dd className="font-semibold text-high-emphasis tabular-nums">
              {formatDuration(interval * 1000)}
            </dd>
          </div>
          <div className="flex items-baseline gap-2">
            <dt className="text-muted-foreground">
              {request ? t("RESPONSE_TIME.REQUEST_TIMEOUT") : t("RESPONSE_TIME.GRACE_PERIOD")}
            </dt>
            <dd className="font-semibold text-high-emphasis tabular-nums">
              {formatDuration(timeout * 1000)}
            </dd>
          </div>
        </dl>

        {/* Figures for the chosen window */}
        <dl className="grid grid-cols-1 gap-2 sm:grid-cols-3">
          <div className="rounded-lg bg-surface-warm px-4 py-3">
            <dt className="text-xs font-medium text-muted-foreground">
              {t("RESPONSE_TIME.UPTIME")}
            </dt>
            <dd className="mt-1 text-2xl font-semibold text-success-ink tabular-nums">
              {metrics.uptimePercentage}%
            </dd>
          </div>
          <div className="rounded-lg bg-surface-warm px-4 py-3">
            <dt className="text-xs font-medium text-muted-foreground">
              {t("RESPONSE_TIME.TOTAL_DOWNTIME")}
            </dt>
            <dd
              className={`mt-1 text-2xl font-semibold tabular-nums ${
                metrics.downtimeCount > 0 ? "text-danger-ink" : "text-high-emphasis"
              }`}
            >
              {metrics.totalDowntime}
            </dd>
          </div>
          <div className="rounded-lg bg-surface-warm px-4 py-3">
            <dt className="text-xs font-medium text-muted-foreground">
              {t("RESPONSE_TIME.INCIDENTS")}
            </dt>
            <dd className="mt-1 text-2xl font-semibold text-high-emphasis tabular-nums">
              {metrics.downtimeCount}
            </dd>
          </div>
        </dl>

        {/* Chart */}
        <ResponsiveContainer width="100%" height={220}>
          <AreaChart data={chartData} margin={{ top: 8, right: 4, bottom: 0, left: 0 }}>
            <defs>
              <linearGradient id={gradientId} x1="0" x2="0" y1="0" y2="1">
                <stop offset="0" stopColor={CHART.line} stopOpacity={0.14} />
                <stop offset="1" stopColor={CHART.line} stopOpacity={0} />
              </linearGradient>
            </defs>

            <CartesianGrid vertical={false} stroke={CHART.grid} />

            <XAxis
              dataKey="ts"
              type="number"
              domain={[rangeStart, now]}
              tickFormatter={(v) =>
                new Date(v).toLocaleTimeString("en-US", {
                  hour12: false,
                  hour: "2-digit",
                  minute: "2-digit",
                })
              }
              tick={{ fontSize: 11, fill: CHART.axis, fontFamily: "var(--font-mono, monospace)" }}
              tickLine={false}
              axisLine={{ stroke: CHART.grid }}
            />

            <YAxis
              domain={[0, 1]}
              ticks={[0, 1]}
              tickFormatter={(v) => (v === 1 ? t("RESPONSE_TIME.UP") : t("RESPONSE_TIME.DOWN"))}
              width={52}
              tick={{ fontSize: 11, fill: CHART.axis }}
              tickLine={false}
              axisLine={false}
            />

            <Tooltip
              content={<CustomTooltip />}
              cursor={{ stroke: CHART.axis, strokeDasharray: "3 4" }}
            />

            <ReferenceLine y={0.5} stroke={CHART.grid} strokeDasharray="3 4" />

            <Area
              type="stepAfter"
              dataKey="status"
              stroke={CHART.line}
              strokeWidth={2}
              fill={`url(#${gradientId})`}
              isAnimationActive={false}
            />
          </AreaChart>
        </ResponsiveContainer>
      </div>
    </section>
  );
};

export default ResponseTime;
