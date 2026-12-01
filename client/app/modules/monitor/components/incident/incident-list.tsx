import type { SortValue } from "@seliseblocks/genesis-os/components";
import { FilterControls } from "@seliseblocks/genesis-os/components";
import { TableLoadingSkeleton } from "@seliseblocks/genesis-os/components";
import { ScrollArea, ScrollBar } from "@/components/ui-kits/scroll-area/scroll-area";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { IncidentTree } from "@/modules/monitor/models/alerts.model";
import {
  CellContext,
  ColumnDef,
  flexRender,
  getCoreRowModel,
  useReactTable,
} from "@tanstack/react-table";
import { useCallback, useMemo } from "react";
import { useIncidentFilterQueryParams } from "./use-incident-query-filter-params";
import { formatDuration } from "@seliseblocks/genesis-os/utils";
import { useT } from "@seliseblocks/genesis-os/i18n";

const parseFailureReason = (reason?: string | null): string | undefined => {
  if (!reason) return undefined; // instead of null
  try {
    const parsed = JSON.parse(reason);
    return parsed?.error || reason;
  } catch {
    return reason.replace(/\\n/g, "").trim() || undefined;
  }
};

type IncidentListProps = {
  isLoading: boolean;
  data: IncidentTree[];
  totalCount?: number;
  showLastStatus?: boolean;
  pageNumber?: number;
  pageSize?: number;
  onPageChange?: (page: number) => void;
  sortQueryParams?: SortValue;
  onSortChange?: (params: SortValue) => void;
};

const IncidentList = ({
  isLoading,
  data,
  showLastStatus,
  totalCount = 0,
  pageNumber = 0,
  pageSize = 10,
  onPageChange,
  sortQueryParams,
  onSortChange,
}: IncidentListProps) => {
  const { t } = useT("monitor.console");
  const { queryParams, setQueryParams } = useIncidentFilterQueryParams({
    property: sortQueryParams?.property || "started_time",
    isDescending: sortQueryParams?.isDescending || true,
  });
  const enableSorting = Boolean(sortQueryParams && onSortChange);
  const sortingValue = useMemo(
    () => ({
      property: queryParams?.sortProperty,
      isDescending: queryParams?.isDescending || false,
    }),
    [queryParams],
  );

  const handlePageChange = (page: number) => {
    if (onPageChange) {
      onPageChange(page);
    } else {
      setQueryParams((params) => ({ ...params, page }));
    }
  };

  const handlePageSizeChange = (pageSize: number) => {
    setQueryParams((params) => ({ ...params, page: 0, pageSize }));
  };

  const handleSortChange = useCallback(
    (params: SortValue) => {
      if (onSortChange) {
        onSortChange(params);
      } else {
        setQueryParams((prev) => ({
          ...prev,
          property: params.property,
          isDescending: params.isDescending,
        }));
      }
    },
    [onSortChange, setQueryParams],
  );

  const columns = useMemo<ColumnDef<IncidentTree>[]>(() => {
    const cols: ColumnDef<IncidentTree>[] = [
      {
        accessorKey: "status",
        header: () => (
          <FilterControls.SortHeader
            key={"status"}
            id="status"
            label={t("common:STATUS")}
            value={sortingValue}
            onChange={handleSortChange}
            isSortingEnabled={enableSorting}
          />
        ),
        cell: ({ row }) => {
          const isResolved = row.original.isResolved;
          return (
            <div className="flex w-[104px] items-center">
              <span
                className={`inline-flex items-center gap-1.5 text-xs font-semibold ${
                  isResolved ? "text-success-ink" : "text-danger-ink"
                }`}
              >
                <span aria-hidden="true" className="h-[7px] w-[7px] rounded-full bg-current" />
                {isResolved ? t("INCIDENT_LIST.RESOLVED") : t("INCIDENT_LIST.UNRESOLVED")}
              </span>
            </div>
          );
        },
      },
      ...(showLastStatus
        ? [
            {
              accessorKey: "lastStatusCode",
              header: () => (
                <FilterControls.SortHeader
                  key={"lastStatusCode"}
                  id="lastStatusCode"
                  label={t("INCIDENT_LIST.COLUMN_STATUS_CODE")}
                  value={sortingValue}
                  onChange={handleSortChange}
                />
              ),
              cell: (cell: CellContext<IncidentTree, string | undefined>) => (
                <div className="flex w-[72px] items-center">
                  <span className="font-mono text-xs text-medium-emphasis">
                    {cell.row.original.lastStatusCode}
                  </span>
                </div>
              ),
            },
          ]
        : []),
      {
        accessorKey: "rootCause",
        header: () => (
          <FilterControls.SortHeader
            key={"rootCause"}
            id="rootCause"
            label={t("INCIDENT_LIST.COLUMN_ROOT_CAUSE")}
            value={sortingValue}
            onChange={handleSortChange}
            isSortingEnabled={enableSorting}
          />
        ),
        cell: ({ row }) => (
          <div className="flex min-w-[220px] max-w-[420px] items-center">
            <span className="break-words text-[13px] text-high-emphasis">
              {parseFailureReason(row.original.failureReason)}
            </span>
          </div>
        ),
      },
      {
        accessorKey: "started_time",
        header: () => (
          <FilterControls.SortHeader
            key={"started_time"}
            id="started_time"
            label={t("INCIDENT_LIST.COLUMN_START_TIME")}
            value={sortingValue}
            defaultValue={{ property: "started_time", isDescending: true }}
            onChange={handleSortChange}
            isSortingEnabled={enableSorting}
          />
        ),
        cell: ({ row }) => {
          const started = new Date(row.original.startTime).toLocaleString();
          return (
            <div className="flex w-[160px] items-center">
              <span className="font-mono text-xs">{started}</span>
            </div>
          );
        },
      },
      {
        accessorKey: "end_time",
        header: () => (
          <FilterControls.SortHeader
            key={"end_time"}
            id="end_time"
            label={t("INCIDENT_LIST.COLUMN_END_TIME")}
            value={sortingValue}
            onChange={handleSortChange}
            isSortingEnabled={enableSorting}
          />
        ),
        cell: ({ row }) => {
          const startTime = new Date(row.original.startTime);
          const endTime = row.original.endTime ? new Date(row.original.endTime) : null;
          const isOngoing = !endTime || endTime < startTime;
          return (
            <div className="flex w-[160px] items-center">
              {isOngoing ? (
                <span className="text-xs font-semibold text-warn-ink">
                  {t("INCIDENT_LIST.ONGOING")}
                </span>
              ) : (
                <span className="font-mono text-xs">{endTime?.toLocaleString()}</span>
              )}
            </div>
          );
        },
      },
      {
        accessorKey: "duration",
        header: () => (
          <FilterControls.SortHeader
            key={"duration"}
            id="duration"
            label={t("INCIDENT_LIST.COLUMN_DURATION")}
            value={sortingValue}
            onChange={handleSortChange}
            isSortingEnabled={enableSorting}
          />
        ),
        cell: ({ row }) => {
          let durationSec = row.original.downtimeDurationSeconds || 0;
          if (durationSec === 0) {
            const now = Date.now();
            const start = new Date(row.original.startTime).getTime();
            durationSec = Math.floor((now - start) / 1000);
          }
          return (
            <div className="flex w-[88px] items-center">
              <span className="font-mono text-xs tabular-nums">
                {formatDuration(durationSec * 1000)}
              </span>
            </div>
          );
        },
      },
    ];
    return cols;
  }, [showLastStatus, sortingValue, handleSortChange, enableSorting, t]);

  const table = useReactTable<IncidentTree>({
    data,
    columns,
    getCoreRowModel: getCoreRowModel(),
  });

  return (
    <div className="min-w-0">
      <ScrollArea className="w-full">
        <Table className="min-w-[780px] text-[13px]">
          <TableHeader>
            {table.getHeaderGroups().map((headerGroup) => (
              <TableRow key={headerGroup.id} className="border-border hover:bg-transparent">
                {headerGroup.headers.map((header) => (
                  <TableHead
                    key={header.id}
                    className="h-[38px] px-2.5 text-xs font-medium text-muted-foreground first:pl-[18px] last:pr-4 md:px-2.5"
                  >
                    {header.isPlaceholder
                      ? null
                      : flexRender(header.column.columnDef.header, header.getContext())}
                  </TableHead>
                ))}
              </TableRow>
            ))}
          </TableHeader>

          {isLoading ? (
            <TableLoadingSkeleton table={table} />
          ) : (
            <TableBody>
              {table.getRowModel().rows.length ? (
                table.getRowModel().rows.map((row) => (
                  <TableRow
                    key={row.id}
                    data-state={row.getIsSelected() && "selected"}
                    className="border-border text-muted-foreground hover:bg-primary/[0.04]"
                  >
                    {row.getVisibleCells().map((cell) => (
                      <TableCell
                        key={cell.id}
                        className="px-2.5 py-2.5 first:pl-[18px] last:pr-4 md:px-2.5 md:py-2.5"
                      >
                        {flexRender(cell.column.columnDef.cell, cell.getContext())}
                      </TableCell>
                    ))}
                  </TableRow>
                ))
              ) : (
                <TableRow>
                  <TableCell
                    colSpan={table.getAllColumns().length}
                    className="h-28 text-center text-[13px] text-muted-foreground"
                  >
                    {t("INCIDENT_LIST.NO_RESULTS")}
                  </TableCell>
                </TableRow>
              )}
            </TableBody>
          )}
        </Table>
        <ScrollBar orientation="horizontal" />
      </ScrollArea>
      {totalCount > pageSize && (
        <div className="flex items-center border-t border-border px-4 py-3 md:justify-end">
          <FilterControls.TablePagination
            pageIndex={pageNumber}
            pageSize={pageSize}
            pageSizeOptions={[5, 10, 15]}
            onPageSizeChange={handlePageSizeChange}
            onPageChange={handlePageChange}
            pageCount={Math.ceil(totalCount / pageSize)}
          />
        </div>
      )}
    </div>
  );
};

export default IncidentList;
