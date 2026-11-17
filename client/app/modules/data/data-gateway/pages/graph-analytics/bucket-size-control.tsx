import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/components/ui-kits/tooltip/tooltip";
import { cn } from "@/lib/utils";
import { GraphLogGranularity } from "@/modules/data/data-gateway/models/graph-log-analytics";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";

const DATA_GATEWAY_ANALYTICS_MODULE = "data.gateway.analytics";

/** Longest range, in calendar days, that hourly buckets still read as a chart (~336 points). */
export const HOURLY_MAX_DAYS = 14;

const OPTIONS: { value: GraphLogGranularity; label: string }[] = [
  { value: "hourly", get label() { return tStatic(DATA_GATEWAY_ANALYTICS_MODULE, "BUCKET_SIZE_CONTROL.HOURLY"); } },
  { value: "daily", get label() { return tStatic(DATA_GATEWAY_ANALYTICS_MODULE, "BUCKET_SIZE_CONTROL.DAILY"); } },
  { value: "weekly", get label() { return tStatic(DATA_GATEWAY_ANALYTICS_MODULE, "BUCKET_SIZE_CONTROL.WEEKLY"); } },
];

interface BucketSizeControlProps {
  value: GraphLogGranularity;
  // eslint-disable-next-line no-unused-vars
  onChange: (value: GraphLogGranularity) => void;
  isHourlyAllowed: boolean;
}

export function BucketSizeControl({ value, onChange, isHourlyAllowed }: BucketSizeControlProps) {
  const { t } = useT(DATA_GATEWAY_ANALYTICS_MODULE);
  return (
    <TooltipProvider delayDuration={150}>
      <div
        role="radiogroup"
        aria-label={t("BUCKET_SIZE_CONTROL.BUCKET_SIZE")}
        className="inline-flex h-8 items-center rounded-md border border-border/40 p-0.5"
      >
        {OPTIONS.map((option) => {
          const isDisabled = option.value === "hourly" && !isHourlyAllowed;
          const isSelected = value === option.value;
          const button = (
            <button
              type="button"
              role="radio"
              aria-checked={isSelected}
              disabled={isDisabled}
              onClick={() => onChange(option.value)}
              className={cn(
                "h-full rounded-sm px-4 text-xs transition-colors",
                "focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring",
                isSelected
                  ? "bg-primary text-primary-foreground"
                  : "text-muted-foreground hover:bg-accent hover:text-foreground",
                isDisabled && "cursor-not-allowed opacity-50 hover:bg-transparent",
              )}
            >
              {option.label}
            </button>
          );

          if (!isDisabled)
            return (
              <span key={option.value} className="h-full">
                {button}
              </span>
            );

          // A disabled button fires no pointer events, so the tooltip hangs off a wrapper.
          return (
            <Tooltip key={option.value}>
              <TooltipTrigger asChild>
                <span tabIndex={0} className="h-full">
                  {button}
                </span>
              </TooltipTrigger>
              <TooltipContent className="text-xs">
                {t("BUCKET_SIZE_CONTROL.HOURLY_IS_AVAILABLE_FOR_RANGES_UP", { HOURLY_MAX_DAYS })}
              </TooltipContent>
            </Tooltip>
          );
        })}
      </div>
    </TooltipProvider>
  );
}
