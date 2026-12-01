import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";

type GlassListSkeletonProps = {
  /** One placeholder table per entry, each with this many rows. */
  sections?: number[];
  columns?: number;
  /** A search-sized bar above the first table. */
  toolbar?: boolean;
  /** A title-sized bar above each table, for pages that head their tables. */
  sectionTitles?: boolean;
  label?: string;
};

/**
 * Loading state for list pages on the frosted layouts: the real page's shape (toolbar, table
 * cards with a header row and rows) rather than a spinner. Built from the kit `Card` signature
 * and `Skeleton`, so the frosted scope turns the cards to glass and the bars to its breathing
 * slate tint (`[data-skeleton]`).
 */
export function GlassListSkeleton({
  sections = [5],
  columns = 4,
  toolbar = false,
  sectionTitles = false,
  label = "Loading",
}: Readonly<GlassListSkeletonProps>) {
  const cols = Array.from({ length: columns }, (_, i) => i);
  return (
    <div role="status" aria-busy="true" aria-label={label} className="flex flex-col gap-6">
      {toolbar && <Skeleton className="h-9 w-64 rounded-sm" />}
      {sections.map((rows, sectionIndex) => (
        <div key={sectionIndex} className="flex flex-col gap-2">
          {sectionTitles && <Skeleton className="h-4 w-32 rounded-sm" />}
          <div className="overflow-hidden rounded-sm border bg-card">
            <div className="flex h-10 items-center gap-6 border-b px-5">
              {cols.map((col) => (
                <Skeleton key={col} className="h-2.5 flex-1 rounded-sm opacity-70" />
              ))}
            </div>
            {Array.from({ length: rows }, (_, row) => (
              <div
                key={row}
                className="flex items-center gap-6 border-b border-border/50 px-5 py-4 last:border-b-0"
              >
                {cols.map((col) => (
                  <Skeleton
                    key={col}
                    className={col === 0 ? "h-4 flex-[1.4] rounded-sm" : "h-4 flex-1 rounded-sm"}
                  />
                ))}
              </div>
            ))}
          </div>
        </div>
      ))}
    </div>
  );
}
