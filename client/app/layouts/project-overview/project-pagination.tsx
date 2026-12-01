import React from "react";
import { ChevronLeft, ChevronRight, ChevronsLeft, ChevronsRight } from "lucide-react";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/layouts/project-overview/project-select";
import { Button } from "@/layouts/project-overview/project-button";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";
/** Rows-per-page choices every table offers, so tables do not each pick their own. */
export const DEFAULT_PAGE_SIZE_OPTIONS = [10, 25, 50];

interface PaginationProps {
  onChange: (pageIndex: number) => void;
  totalCount: number;
  pageSizeOptions?: number[];
  pageSize: number;
  page: number;
  onPageSizeChange?: (pageSize: number) => void;
  /** Tightens spacing and control sizes for placement inside a card footer or side panel. */
  compact?: boolean;
}
const COMPACT_BUTTON = "h-7 w-7 md:h-8 md:w-8";

/**
 * Offer only sizes that change what is shown: every size below the total plus the first one
 * that fits it all. When even the smallest size fits every row, there is nothing to choose.
 * A size from an old link or a saved filter stays listed, so the select shows what is on screen.
 */
export function getSizeChoices(options: number[], pageSize: number, totalCount: number): number[] {
  if (options.length === 0 || totalCount <= Math.min(...options)) return [];
  const firstFitAll = options.find((size) => size >= totalCount);
  const choices = options.filter((size) => size < totalCount || size === firstFitAll);
  return choices.includes(pageSize) ? choices : [...choices, pageSize].sort((x, y) => x - y);
}

export function Pagination({
  page,
  onChange,
  totalCount,
  pageSizeOptions = DEFAULT_PAGE_SIZE_OPTIONS,
  pageSize,
  onPageSizeChange,
  compact,
}: Readonly<PaginationProps>) {
  const { t } = useT("os.shared");
  const pageChangeHandler = (page: number) => {
    onChange(page);
  };
  const canGoPreviousPage = !!page;
  const totalPage = Math.max(1, Math.ceil(totalCount / pageSize) || 0);
  const canGoNextPage = page < totalPage - 1;
  const sizeChoices = getSizeChoices(pageSizeOptions, pageSize, totalCount);
  const onPageSizeChangeHandler = (value: string) => {
    if (onPageSizeChange) onPageSizeChange(+value);
  };
  return (
    <div
      className={cn(
        "flex flex-col gap-0 md:flex-row md:gap-8",
        compact && "flex-row items-center gap-2",
      )}
    >
      {onPageSizeChange && sizeChoices.length > 1 ? (
        <div className={cn("flex items-center space-x-2", compact && "shrink-0 space-x-1.5")}>
          <p className={cn("text-sm font-medium", compact && "hidden md:block")}>
            {t("PAGINATION.ROWS_PER_PAGE")}
          </p>
          <Select value={`${pageSize}`} onValueChange={onPageSizeChangeHandler}>
            <SelectTrigger
              className={cn(
                "h-8 w-[70px]",
                compact && "h-7 w-[58px] text-xs md:h-8 md:w-[70px] md:text-sm",
              )}
            >
              <SelectValue placeholder={pageSize} />
            </SelectTrigger>
            <SelectContent side="top">
              {sizeChoices.map((pageSize) => (
                <SelectItem key={pageSize} value={`${pageSize}`}>
                  {pageSize}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
      ) : (
        ""
      )}
      <div className={cn("mt-2 flex items-center gap-4 md:mt-0", compact && "mt-0 gap-2")}>
        <div
          className={cn(
            "flex items-center justify-center whitespace-nowrap text-sm font-medium",
            compact && "text-xs md:text-sm",
          )}
        >
          {t("PAGINATION.PAGE_OF", { page: page + 1, total: totalPage })}
        </div>
        <div className={cn("flex items-center gap-1", compact && "gap-0.5")}>
          <Button
            aria-label={t("PAGINATION.GO_TO_FIRST_PAGE")}
            variant="outline"
            className={cn(
              "flex h-8 w-8 p-0 disabled:cursor-not-allowed",
              compact && COMPACT_BUTTON,
            )}
            onClick={() => {
              pageChangeHandler(0);
            }}
            disabled={!canGoPreviousPage}
          >
            <ChevronsLeft className="h-4 w-4" />
          </Button>
          <Button
            aria-label={t("PAGINATION.GO_TO_PREVIOUS_PAGE")}
            variant="outline"
            className={cn("h-8 w-8 p-0", compact && COMPACT_BUTTON)}
            onClick={() => {
              pageChangeHandler(page - 1);
            }}
            disabled={!canGoPreviousPage}
          >
            <ChevronLeft className="h-4 w-4" />
          </Button>
          <Button
            aria-label={t("PAGINATION.GO_TO_NEXT_PAGE")}
            variant="outline"
            className={cn("h-8 w-8 p-0", compact && COMPACT_BUTTON)}
            onClick={() => {
              pageChangeHandler(page + 1);
            }}
            disabled={!canGoNextPage}
          >
            <ChevronRight className="h-4 w-4" />
          </Button>
          <Button
            aria-label={t("PAGINATION.GO_TO_LAST_PAGE")}
            variant="outline"
            className={cn("flex h-8 w-8 p-0", compact && COMPACT_BUTTON)}
            onClick={() => {
              pageChangeHandler(totalPage - 1);
            }}
            disabled={!canGoNextPage}
          >
            <ChevronsRight className="h-4 w-4" />
          </Button>
        </div>
      </div>
    </div>
  );
}
