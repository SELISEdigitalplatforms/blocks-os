import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";

/**
 * What the placeholder mirrors, so content arrives in the shape the reader was already looking at:
 * - `list`: rows of an icon and a line (tables, logs, pickers);
 * - `form`: label and field pairs;
 * - `detail`: a title block over a few sections (detail pages);
 * - `code`: lines of varied length (source, JSON, previews);
 * - `chart`: a plot area (analytics cards);
 * - `canvas`: one large surface (the workflow editor).
 */
export type ContentSkeletonVariant = "list" | "form" | "detail" | "code" | "chart" | "canvas";

const CODE_WIDTHS = ["w-2/5", "w-3/4", "w-1/2", "w-5/6", "w-2/3", "w-1/3", "w-3/5", "w-1/2"];

/**
 * The loading state for content: a skeleton in the content's shape instead of a spinner. Spinners
 * stay for actions in progress (a button, a request being sent, a restore running), where nothing
 * is about to appear in place. The bars use the kit `Skeleton`, so on the frosted pages they take
 * the glass tint and breathe slowly.
 */
export function ContentSkeleton({
  variant = "list",
  rows,
  className,
  label,
}: Readonly<{
  variant?: ContentSkeletonVariant;
  /** Rows, fields or lines; each variant has a sensible default. */
  rows?: number;
  className?: string;
  /** Screen-reader text; defaults to "Loading". */
  label?: string;
}>) {
  const { t } = useT("os.shared");
  const count = (fallback: number) => Array.from({ length: rows ?? fallback }, (_, index) => index);

  return (
    <div
      role="status"
      aria-busy="true"
      aria-label={label ?? t("common:LOADING")}
      className={cn("w-full", className)}
    >
      {variant === "list" && (
        <div className="flex flex-col divide-y divide-border/50">
          {count(6).map((index) => (
            <div key={index} className="flex min-h-[52px] items-center gap-3 py-2.5">
              <Skeleton className="h-8 w-8 shrink-0 rounded-full" />
              <div className="flex flex-1 flex-col gap-1.5">
                <Skeleton className="h-3.5 w-2/5 rounded-sm" />
                <Skeleton className="h-3 w-3/5 rounded-sm opacity-70" />
              </div>
            </div>
          ))}
        </div>
      )}

      {variant === "form" && (
        <div className="flex flex-col gap-5">
          {count(4).map((index) => (
            <div key={index} className="flex flex-col gap-2">
              <Skeleton className="h-3.5 w-28 rounded-sm" />
              <Skeleton className="h-10 w-full rounded-sm" />
            </div>
          ))}
        </div>
      )}

      {variant === "detail" && (
        <div className="flex flex-col gap-6">
          <div className="flex items-center gap-3">
            <Skeleton className="h-11 w-11 shrink-0 rounded-sm" />
            <div className="flex flex-1 flex-col gap-2">
              <Skeleton className="h-5 w-1/3 rounded-sm" />
              <Skeleton className="h-3.5 w-1/2 rounded-sm opacity-70" />
            </div>
          </div>
          {count(3).map((index) => (
            <div key={index} className="flex flex-col gap-2">
              <Skeleton className="h-4 w-40 rounded-sm" />
              <Skeleton className="h-24 w-full rounded-sm" />
            </div>
          ))}
        </div>
      )}

      {variant === "code" && (
        <div className="flex flex-col gap-2.5">
          {count(8).map((index) => (
            <Skeleton
              key={index}
              className={cn("h-3 rounded-sm", CODE_WIDTHS[index % CODE_WIDTHS.length])}
            />
          ))}
        </div>
      )}

      {variant === "chart" && (
        <div className="flex h-full min-h-[160px] items-end gap-2">
          {["h-1/3", "h-2/3", "h-1/2", "h-5/6", "h-2/5", "h-3/4", "h-1/2", "h-2/3"].map(
            (height, index) => (
              <Skeleton key={index} className={cn("w-full rounded-sm", height)} />
            ),
          )}
        </div>
      )}

      {variant === "canvas" && <Skeleton className="h-full min-h-[320px] w-full rounded-sm" />}
    </div>
  );
}
