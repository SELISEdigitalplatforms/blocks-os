"use client";

import { Button } from "@/components/ui-kits/button/button";
import {
  getVisiblePageSizeOptions,
  isPaginationRedundant,
} from "@/modules/data/components/ui-kits/pagination/pagination-utils";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import { ChevronFirst, ChevronLast, ChevronLeft, ChevronRight } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";

const PAGE_SIZE_OPTIONS = [10, 50, 100, 200] as const;

interface PaginationProps {
  pageNo: number;
  pageSize: number;
  totalPages: number;
  totalCount: number;
  isLoading: boolean;
  onPageChange: (page: number) => void;
  onPageSizeChange: (value: string) => void;
  className?: string;
}

export function Pagination({
  pageNo,
  pageSize,
  totalPages,
  totalCount,
  isLoading,
  onPageChange,
  onPageSizeChange,
  className,
}: PaginationProps) {
  const { t } = useT("data.gateway.schema");
  if (isPaginationRedundant(PAGE_SIZE_OPTIONS, totalCount, pageSize, pageNo <= 1)) return null;

  const pageCount = Math.max(1, totalPages);
  const pageSizeOptions = getVisiblePageSizeOptions(PAGE_SIZE_OPTIONS, totalCount, pageSize);

  return (
    <div
      className={cn(
        "flex flex-wrap items-center justify-end gap-4 border-t border-border/50 px-5 py-3",
        className,
      )}
    >
      {pageSizeOptions.length > 1 && (
        <div className="flex items-center gap-2">
          <span className="hidden text-xs text-muted-foreground sm:inline">{t("SHARED_PAGINATION.ROWS_PER_PAGE")}</span>
          <Select value={String(pageSize)} onValueChange={onPageSizeChange} disabled={isLoading}>
            <SelectTrigger className="h-7 w-[72px] text-xs">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {pageSizeOptions.map((size) => (
                <SelectItem key={size} value={String(size)} className="text-xs">
                  {size}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
      )}

      <div className="flex items-center gap-3">
        <span className="text-xs text-muted-foreground">
          {t("SHARED_PAGINATION.PAGE_PAGENO_OF_PAGECOUNT", { pageNo, pageCount })}
        </span>
        <div className="flex items-center gap-1">
          <Button
            size="icon"
            variant="outline"
            className="h-7 w-7"
            disabled={pageNo <= 1 || isLoading}
            onClick={() => onPageChange(1)}
            title={t("SHARED_PAGINATION.FIRST_PAGE")}
          >
            <ChevronFirst className="h-4 w-4" />
          </Button>
          <Button
            size="icon"
            variant="outline"
            className="h-7 w-7"
            disabled={pageNo <= 1 || isLoading}
            onClick={() => onPageChange(pageNo - 1)}
            title={t("SHARED_PAGINATION.PREVIOUS_PAGE")}
          >
            <ChevronLeft className="h-4 w-4" />
          </Button>
          <Button
            size="icon"
            variant="outline"
            className="h-7 w-7"
            disabled={pageNo >= pageCount || isLoading}
            onClick={() => onPageChange(pageNo + 1)}
            title={t("SHARED_PAGINATION.NEXT_PAGE")}
          >
            <ChevronRight className="h-4 w-4" />
          </Button>
          <Button
            size="icon"
            variant="outline"
            className="h-7 w-7"
            disabled={pageNo >= pageCount || isLoading}
            onClick={() => onPageChange(pageCount)}
            title={t("SHARED_PAGINATION.LAST_PAGE")}
          >
            <ChevronLast className="h-4 w-4" />
          </Button>
        </div>
      </div>
    </div>
  );
}
