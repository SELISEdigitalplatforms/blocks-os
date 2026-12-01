import type { ReactNode } from "react";
import { cn } from "@/lib/utils";

type MonitorPageHeaderProps = {
  title: ReactNode;
  /** One muted line under the title. */
  description?: ReactNode;
  /** Sits before the title, e.g. a back button. */
  leading?: ReactNode;
  /** Right-aligned controls; they wrap under the title on narrow screens. */
  actions?: ReactNode;
  className?: string;
  titleClassName?: string;
};

/** The title block every monitor page opens with: large title, muted line, actions on the right. */
export function MonitorPageHeader({
  title,
  description,
  leading,
  actions,
  className,
  titleClassName,
}: MonitorPageHeaderProps) {
  return (
    <div className={cn("flex flex-wrap items-end justify-between gap-4", className)}>
      <div className="flex min-w-0 items-start gap-1.5">
        {leading}
        <div className="min-w-0">
          <h1
            className={cn(
              "text-2xl font-semibold leading-[1.15] tracking-[-0.032em] text-high-emphasis sm:text-[28px]",
              titleClassName,
            )}
          >
            {title}
          </h1>
          {description && <p className="mt-1.5 text-[13px] text-muted-foreground">{description}</p>}
        </div>
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </div>
  );
}

/** A frosted section's title row: 15px title, optional controls on the right, hairline below. */
export function SectionHeader({
  id,
  title,
  description,
  children,
  className,
}: {
  id?: string;
  title: ReactNode;
  description?: ReactNode;
  children?: ReactNode;
  className?: string;
}) {
  return (
    <div
      className={cn(
        "flex min-h-[54px] flex-wrap items-center justify-between gap-x-3.5 gap-y-2.5 border-b border-border py-2 pl-[18px] pr-3",
        className,
      )}
    >
      <div className="min-w-0">
        <h2 id={id} className="text-[15px] font-semibold tracking-[-0.01em] text-high-emphasis">
          {title}
        </h2>
        {description && <p className="text-xs text-muted-foreground">{description}</p>}
      </div>
      {children}
    </div>
  );
}

/**
 * Segmented control styling (the artboard's time-range / level switch): a quiet track with the
 * chosen option raised on a card surface. For Radix `TabsList` / `TabsTrigger` or plain buttons
 * with `aria-pressed`.
 */
export const segmentedTrackClass =
  "inline-flex h-auto items-center gap-0.5 rounded-lg bg-surface-warm p-[3px] text-muted-foreground";
export const segmentedItemClass =
  "inline-flex h-7 cursor-pointer items-center justify-center whitespace-nowrap rounded-lg px-2.5 text-[13px] font-semibold text-muted-foreground transition-colors hover:text-high-emphasis focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring data-[state=active]:bg-card data-[state=active]:text-high-emphasis data-[state=active]:shadow-xs aria-pressed:bg-card aria-pressed:text-high-emphasis aria-pressed:shadow-xs";
