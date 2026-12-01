import { useId, type ReactNode } from "react";
import { cn } from "@/lib/utils";

/**
 * One Overview section in the console's pattern (`/app/console`, DESIGN.md): a small bold
 * uppercase heading with an optional count and a muted one-line description, the section's
 * own tools on the right, then a plain solid card holding the content.
 */
export function OverviewSection({
  title,
  description,
  count,
  tools,
  className,
  children,
}: {
  title: string;
  description?: string;
  count?: ReactNode;
  tools?: ReactNode;
  className?: string;
  children: ReactNode;
}) {
  const headingId = useId();
  return (
    <section aria-labelledby={headingId} className={cn("flex min-w-0 flex-col gap-3", className)}>
      <header className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2">
        <div className="flex min-h-9 min-w-0 flex-wrap items-center gap-x-2.5 gap-y-1">
          <h2
            id={headingId}
            className="flex items-baseline gap-2 text-[13px] font-bold uppercase tracking-[0.06em] text-high-emphasis"
          >
            {title}
            {count !== undefined && (
              <span className="rounded-[4px] bg-surface-warm px-1 text-[10px] font-semibold leading-4 tabular-nums tracking-normal text-high-emphasis">
                {count}
              </span>
            )}
          </h2>
          {description && <p className="text-[13px] text-muted-foreground">{description}</p>}
        </div>
        {tools && (
          <div className="flex max-w-full flex-wrap items-center gap-2 lg:shrink-0 lg:justify-end">
            {tools}
          </div>
        )}
      </header>
      <div className="min-w-0 flex-1 overflow-hidden rounded-sm bg-card shadow-surface-ring">
        {children}
      </div>
    </section>
  );
}
