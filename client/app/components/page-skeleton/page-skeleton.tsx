import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";

/**
 * A neutral page placeholder for when the page itself isn't known yet (the project layout
 * checking access): a title and description, then one card of list rows. Laid out like the
 * project pages (`p-6`, PageHeader, a card), so nothing jumps when the real page arrives.
 */
export function PageSkeleton({ label }: { label: string }) {
  return (
    <main aria-busy="true" aria-label={label} className="flex flex-col gap-6 p-6">
      <div className="space-y-2">
        <Skeleton className="h-7 w-44 rounded-sm" />
        <Skeleton className="h-4 w-72 max-w-full rounded-sm" />
      </div>
      <div className="overflow-hidden rounded-sm bg-card shadow-surface-ring" aria-hidden="true">
        {Array.from({ length: 5 }).map((_, row) => (
          <div
            key={row}
            className="flex items-center gap-4 border-t border-border/50 px-5 py-4 first:border-t-0"
          >
            <Skeleton className="h-8 w-8 shrink-0 rounded-sm" />
            <Skeleton className="h-3.5 w-1/4 rounded-sm" />
            <Skeleton className="ml-auto h-3.5 w-1/5 rounded-sm" />
          </div>
        ))}
      </div>
    </main>
  );
}
