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
import AlertAction from "@/modules/monitor/components/alert/alert-action";
import {
  isManagedByBlocks,
  resolveMonitorSourceType,
} from "@/modules/monitor/components/alert-recipients/alert-recipients.utils";
import ProgressBar from "@/modules/monitor/components/alert/progress-bar";
import { AlertTree } from "@/modules/monitor/models/alerts.model";
import { formatDate } from "@seliseblocks/genesis-os/utils";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { useMonitorPath } from "@/modules/monitor/hooks/use-monitor-path";
import { ColumnDef, flexRender, getCoreRowModel, useReactTable } from "@tanstack/react-table";
import { ArrowDown, ArrowUp } from "lucide-react";
import { useCallback, useMemo } from "react";
import { useNavigate } from "react-router";
import { useAlertFilterQueryParams } from "./use-alert-filter-query-params";
import { useT } from "@seliseblocks/genesis-os/i18n";

type AlertsListProps = {
  data: AlertTree[];
  isLoading: boolean;
  sortQueryParams: SortValue;
  onSortChange: (params: SortValue) => void;
};

const UPTIME_DATE_FORMAT: Intl.DateTimeFormatOptions = {
  month: "short",
  day: "numeric",
  year: "numeric",
};

const EMPTY_VALUE = "-";

/**
 * The model types the incident date as `Date`, but the API also sends an ISO
 * string, null, and the C# `DateTime.MinValue` sentinel. Normalise all of them
 * here and return null for anything unusable, so no caller can hand an invalid
 * Date to `Intl.DateTimeFormat` (which throws rather than degrading).
 */
const toValidDate = (value: Date | string | null | undefined): Date | null => {
  if (!value) return null;
  const date = value instanceof Date ? value : new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
};

/**
 * `DateTime.MinValue` is year 0001 UTC, but a positive UTC offset pushes it back
 * into year 0, so treat anything at or below year 1 as "no incident recorded".
 *
 * This is deliberately a year check rather than an exact match on the minimum
 * date: the ticket specifies one (C1), and it stays correct however the backend
 * serialises the sentinel. The tradeoff is that a genuine year-1 timestamp would
 * also be read as "never" -- not a real case for uptime monitoring.
 */
const isNeverSentinel = (date: Date) => date.getUTCFullYear() <= 1;

export function AlertsList({ data, isLoading, sortQueryParams, onSortChange }: AlertsListProps) {
  const { t } = useT("monitor.alerts");
  const navigate = useNavigate();
  const scoped = useMonitorPath();
  const projectKey = useProjectStore()?.selectedProject?.tenantId || "";
  const { queryParams } = useAlertFilterQueryParams();

  const handleRowClick = useCallback(
    (itemId: string) => {
      if (itemId) {
        navigate(scoped(`monitor/${itemId}`));
      }
    },
    [navigate, scoped],
  );

  const columns = useMemo<ColumnDef<AlertTree>[]>(
    () => [
      {
        accessorKey: "name",
        header: () => (
          <FilterControls.SortHeader
            key={"name"}
            id="name"
            label={t("common:NAME")}
            value={sortQueryParams}
            defaultValue={{ property: "name", isDescending: false }}
            onChange={onSortChange}
            className="sm:w-[150px] w-[180px]"
          />
        ),
        cell: ({ row }) => {
          const name =
            row.original?.name || row.original.operationName || t("ALERTS_LIST.NOT_AVAILABLE");
          return (
            <div className="flex w-[180px] items-center">
              {/* The row's keyboard path: the row itself is clickable for the pointer, this
                  button reaches the same detail page from the keyboard. */}
              <button
                type="button"
                className="cursor-pointer break-all rounded-sm text-left text-[13px] font-medium text-high-emphasis hover:underline focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
                onClick={(event) => {
                  event.stopPropagation();
                  handleRowClick(row.original.itemId);
                }}
              >
                {name}
              </button>
            </div>
          );
        },
      },
      {
        accessorKey: "monitorType",
        header: () => (
          <FilterControls.SortHeader
            key={"monitor_type"}
            id="monitor_type"
            label={t("ALERTS_LIST.COLUMN_MONITOR_TYPE")}
            value={sortQueryParams}
            onChange={onSortChange}
            className="sm:w-[150px] w-[180px]"
          />
        ),
        cell: ({ row }) => {
          const monitorType =
            row.original.monitorConfigurationType === 0
              ? t("ALERTS_LIST.HTTP_CHECK")
              : t("ALERTS_LIST.HEARTBEAT");
          return (
            <div className="flex w-[120px] items-center">
              <span className="break-all">{monitorType}</span>
            </div>
          );
        },
      },
      {
        accessorKey: "url",
        header: () => (
          <FilterControls.SortHeader
            key={"url"}
            id="url"
            label={t("ALERTS_LIST.COLUMN_URL")}
            value={sortQueryParams}
            onChange={onSortChange}
            className="sm:w-[150px] w-[180px]"
          />
        ),
        cell: ({ row }) => {
          const url =
            row.original.url || row.original.request?.url || t("ALERTS_LIST.NOT_AVAILABLE");
          return (
            <div className="flex w-[200px] items-center">
              <span className="break-all font-mono text-xs">{url}</span>
            </div>
          );
        },
      },

      {
        accessorKey: "taggedService",
        header: () => (
          <FilterControls.SortHeader
            key={"tagged_service"}
            id="tagged_service"
            label={t("ALERTS_LIST.COLUMN_TAGGED_SERVICE")}
            value={sortQueryParams}
            onChange={onSortChange}
            className="sm:w-[150px] w-[180px]"
          />
        ),
        cell: ({ row }) => {
          const value = row.original.repoName || row.original.externalServiceName || "-";

          return (
            <div className="flex w-[150px] items-center">
              <span className="break-all font-mono text-xs text-medium-emphasis">{value}</span>
            </div>
          );
        },
      },

      {
        accessorKey: "uptime",
        header: () => (
          <FilterControls.SortHeader
            key={"uptime"}
            id="uptime"
            label={t("ALERTS_LIST.COLUMN_UPTIME")}
            value={sortQueryParams}
            onChange={onSortChange}
            className="sm:w-[150px] w-[180px]"
          />
        ),
        cell: ({ row }) => {
          const { lastIncidentAt, currentStatus, createdDate } = row.original;

          // Show the date of the last incident, or when the service was created
          // if nothing has happened yet. This used to format `Date.now() - time`,
          // an elapsed duration, which Intl read as a millisecond epoch and
          // rendered as a date in 1970.
          const incidentDate = toValidDate(lastIncidentAt as Date | string | null);
          const uptimeDate =
            incidentDate && !isNeverSentinel(incidentDate)
              ? incidentDate
              : toValidDate(createdDate);
          const formattedDate = uptimeDate
            ? formatDate(uptimeDate, UPTIME_DATE_FORMAT)
            : EMPTY_VALUE;

          return (
            <div className="flex w-[140px] items-center whitespace-nowrap">
              <span className="tabular-nums">{formattedDate}</span>
              {currentStatus ? (
                <ArrowUp aria-hidden="true" className="ml-1 h-4 w-4 text-success-ink" />
              ) : (
                <ArrowDown aria-hidden="true" className="ml-1 h-4 w-4 text-danger-ink" />
              )}
            </div>
          );
        },
      },

      {
        accessorKey: "status",
        header: () => (
          <FilterControls.SortHeader
            key={"status"}
            id="status"
            label={t("common:STATUS")}
            value={sortQueryParams}
            onChange={onSortChange}
          />
        ),
        cell: ({ row }) => {
          const incidentList = row.original.incidentSummaries;
          const status = row.original.currentStatus;
          // Strictly `=== false`, not `!isActive`: a row whose payload omits the field must read
          // as active. The AlertAction call below uses `?? false` for the opposite reason -- see
          // its own comment -- so the two defaults differ on purpose.
          const isPaused = row.original.isActive === false;
          return (
            <div className="flex justify-start">
              {isPaused ? (
                // Replaces the bar rather than sitting beside it: 24 hours of green/red is a
                // health display, and health is not meaningful while a monitor is paused.
                <span className="inline-flex w-fit items-center gap-1.5 rounded-full bg-surface-warm px-2.5 py-1 text-[11px] font-medium text-muted-foreground">
                  <span aria-hidden="true" className="h-1.5 w-1.5 rounded-full bg-current" />
                  {t("ALERTS_LIST.PAUSED")}
                </span>
              ) : (
                <ProgressBar incidents={incidentList} status={status} />
              )}
            </div>
          );
        },
      },
      {
        accessorKey: "AlertActions",
        header: () => <span className="sr-only">{t("common:ACTIONS")}</span>,
        cell: ({ row }) => {
          const request = row.original.monitorConfigurationType === 0 ? true : false;
          const name = row.original?.name;
          const monitorSourceType = resolveMonitorSourceType(row.original);
          // Blocks-managed monitors cannot be paused, resumed or deleted from here.
          if (isManagedByBlocks(monitorSourceType)) return null;
          return (
            <div
              onClick={(e) => e.stopPropagation()}
              onKeyDown={(e) => e.stopPropagation()}
              className="flex justify-end"
            >
              <AlertAction
                monitorId={row.original.itemId as string}
                isActive={row.original.isActive ?? false}
                goBack={false}
                request={request}
                name={name as string}
                projectKey={projectKey}
                monitorSourceType={monitorSourceType}
              />
            </div>
          );
        },
      },
    ],
    [onSortChange, sortQueryParams, projectKey, t, handleRowClick],
  );
  const table = useReactTable({
    data,
    columns,
    getCoreRowModel: getCoreRowModel(),
    state: {
      columnVisibility: {
        taggedService: queryParams.tab === "all",
      },
    },
  });

  return (
    <ScrollArea className="w-full">
      <Table className="min-w-[860px] text-[13px]">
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
            {table.getRowModel().rows?.length ? (
              table.getRowModel().rows.map((row) => (
                <TableRow
                  key={row.id}
                  data-state={row.getIsSelected() && "selected"}
                  className="cursor-pointer border-border text-muted-foreground hover:bg-primary/[0.04]"
                  onClick={() => handleRowClick(row.original.itemId)}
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
                  {t("ALERTS_LIST.NO_RESULTS")}
                </TableCell>
              </TableRow>
            )}
          </TableBody>
        )}
      </Table>

      <ScrollBar orientation="horizontal" />
    </ScrollArea>
  );
}
