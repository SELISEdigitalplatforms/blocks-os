import { Card } from "./console-card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";

/** Mirrors the project card: building and name, the environment strip, then the footer. */
export const ProjectCardLoadingSkeleton = () => {
  return (
    <Card className="flex h-full flex-col overflow-hidden rounded-sm bg-card p-0 shadow-surface-ring">
      <div className="flex items-start gap-3 px-4 pt-4">
        <Skeleton data-skeleton className="h-14 w-12 shrink-0 rounded-sm" />
        <div className="min-w-0 flex-1">
          <div className="flex h-5 items-center">
            <Skeleton data-skeleton className="h-4 w-4/5" />
          </div>
          <div className="mt-1 flex h-8 flex-col justify-center gap-1">
            <Skeleton data-skeleton className="h-3 w-4/5" />
            <Skeleton data-skeleton className="h-3 w-3/5" />
          </div>
        </div>
        <Skeleton data-skeleton className="h-8 w-8 shrink-0 rounded-sm" />
      </div>
      <div className="px-4 pb-4 pt-3.5">
        <div className="flex h-4 items-center">
          <Skeleton data-skeleton className="h-3 w-28" />
        </div>
        <div className="mt-1.5 flex h-6 items-center justify-between gap-3">
          <Skeleton data-skeleton className="h-5 w-28 rounded-[5px]" />
          <Skeleton data-skeleton className="h-5 w-16 rounded-full" />
        </div>
      </div>
      <div className="mt-auto flex h-[41px] items-center gap-3 border-t border-border/60 px-4 py-2">
        <Skeleton data-skeleton className="h-3 w-28" />
        <Skeleton data-skeleton className="ml-auto h-3 w-16" />
      </div>
    </Card>
  );
};

/** Mirrors a list-view row: a compact `bg-card` bar rather than the grid tile's full card. */
export const ProjectListRowLoadingSkeleton = () => {
  return (
    <Card className="flex h-14 items-center gap-4 rounded-sm bg-card px-4 py-2 shadow-surface-ring">
      <Skeleton data-skeleton className="h-4 w-32" />
      <Skeleton data-skeleton className="h-5 w-16 shrink-0 rounded-full" />
      <Skeleton data-skeleton className="ml-auto h-4 w-20 shrink-0" />
      <Skeleton data-skeleton className="h-8 w-8 shrink-0 rounded-md" />
    </Card>
  );
};
