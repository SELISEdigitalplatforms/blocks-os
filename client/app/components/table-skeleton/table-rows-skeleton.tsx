import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { TableCell, TableRow } from "@/components/ui-kits/table/table";

// Varied widths so the placeholder reads as a table of real values, not a stack of bars.
const WIDTHS = ["w-3/4", "w-1/2", "w-2/3", "w-2/5", "w-3/5"];

/**
 * Placeholder rows for a kit table: one short bar per cell at varied widths, an avatar and
 * two lines in the first cell when `avatar` is set, and a small square for a trailing
 * actions column.
 */
export function TableRowsSkeleton({
  columns,
  rows = 5,
  avatar = false,
  actions = false,
}: {
  columns: number;
  rows?: number;
  avatar?: boolean;
  actions?: boolean;
}) {
  return (
    <>
      {Array.from({ length: rows }).map((_, row) => (
        <TableRow key={row} aria-hidden="true">
          {Array.from({ length: columns }).map((_, column) => {
            const isLast = column === columns - 1;
            if (actions && isLast) {
              return (
                <TableCell key={column}>
                  <Skeleton className="ml-auto h-7 w-7 rounded-sm" />
                </TableCell>
              );
            }
            if (avatar && column === 0) {
              return (
                <TableCell key={column}>
                  <div className="flex items-center gap-3">
                    <Skeleton className="h-8 w-8 shrink-0 rounded-full" />
                    <div className="min-w-0 flex-1 space-y-1.5">
                      <Skeleton className="h-3.5 w-28 rounded-sm" />
                      <Skeleton className="h-3 w-40 max-w-full rounded-sm" />
                    </div>
                  </div>
                </TableCell>
              );
            }
            return (
              <TableCell key={column}>
                <Skeleton
                  className={`h-3.5 rounded-sm ${WIDTHS[(row + column) % WIDTHS.length]}`}
                />
              </TableCell>
            );
          })}
        </TableRow>
      ))}
    </>
  );
}
