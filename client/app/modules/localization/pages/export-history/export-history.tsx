import { useMemo, useState } from "react";
import { ArrowLeft, Download, FileX, Loader2 } from "lucide-react";
import { LocalizationBreadcrumb } from "@/modules/localization/components/shared/localization-breadcrumb/localization-breadcrumb";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/components/ui-kits/tooltip/tooltip";
import { toast } from "@/hooks/use-toast";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { useGetExportHistory } from "@/modules/localization/hooks/use-language-manager";
import type { ExportStatus, IExportFileDetails } from "@/modules/localization/models/language";
import { downloadExportFile } from "@/modules/localization/components/export-tracker/download-export";
import { jobErrorText } from "@/modules/localization/components/export-tracker/export-error-text";
import { ExportHistoryFilters } from "./export-history-filters";
import { Pagination } from "@/modules/localization/components/shared/pagination/pagination";
import { ScrollArea } from "@/components/ui-kits/scroll-area/scroll-area";

const MODULE = "localization.tools";

/** The status a row reads as: rows from before the status existed are Ready. */
const statusOf = (item: IExportFileDetails): ExportStatus => item.status ?? "Ready";

const STATUS_CHIPS: Record<ExportStatus, { label: string; variant: "info" | "success" | "error" }> =
  {
    InProgress: { label: "EXPORT_HISTORY.STATUS_IN_PROGRESS", variant: "info" },
    Ready: { label: "EXPORT_HISTORY.STATUS_READY", variant: "success" },
    Failed: { label: "EXPORT_HISTORY.STATUS_FAILED", variant: "error" },
  };

/** Columns shown from 768 px only. */
const WIDE_ONLY = "hidden md:table-cell";

export const ExportHistory = () => {
  const { t } = useT(MODULE);
  const projectKey = useProjectStore()?.selectedProject?.tenantId || "";
  const [filters, setFilters] = useState<{
    searchText?: string;
    startDate?: string;
    endDate?: string;
  }>({ searchText: "", startDate: "", endDate: "" });
  const [pageNumber, setPageNumber] = useState<number>(0);
  const [pageSize] = useState<number>(10);
  const formattedStartDate = filters.startDate ? filters.startDate : "";

  const getFormattedEndDate = (): string => {
    if (filters.endDate) {
      const dateStr = filters.endDate.split("T")[0];
      return `${dateStr}T23:59:59.999Z`;
    }
    if (filters.startDate) {
      const dateStr = filters.startDate.split("T")[0];
      return `${dateStr}T23:59:59.999Z`;
    }
    return "";
  };

  const formattedEndDate = getFormattedEndDate();

  // Refreshes every 5 s while a row on the page is in progress, and not otherwise (see useGetExportHistory).
  const { data: exportHistoryData, isLoading: isLoadingExportHistory } = useGetExportHistory(
    pageNumber,
    pageSize,
    projectKey,
    {
      searchText: filters.searchText,
      startDate: formattedStartDate,
      endDate: formattedEndDate,
    },
  );

  const rows = useMemo(() => exportHistoryData?.uilmExportedFiles ?? [], [exportHistoryData]);
  const totalCount = exportHistoryData?.totalCount ?? 0;
  const hasFilters = Boolean(filters.searchText || filters.startDate || filters.endDate);

  // Announces each row that finished since the last refresh ("{file} is ready" / "{file} failed"), comparing
  // with the rows of the previous render (React's "information from previous renders" pattern).
  const [announcement, setAnnouncement] = useState("");
  const [previousRows, setPreviousRows] = useState(rows);
  if (rows !== previousRows) {
    const before = new Map(previousRows.map((row) => [row.fileId, statusOf(row)]));
    const messages = rows
      .filter((row) => before.get(row.fileId) === "InProgress" && statusOf(row) !== "InProgress")
      .map((row) =>
        t(
          statusOf(row) === "Ready"
            ? "EXPORT_HISTORY.ANNOUNCE_READY"
            : "EXPORT_HISTORY.ANNOUNCE_FAILED",
          {
            fileName: row.fileName,
          },
        ),
      );
    setPreviousRows(rows);
    if (messages.length > 0) setAnnouncement(messages.join(". "));
  }

  const downloadSelectedFile = async (item: IExportFileDetails) => {
    try {
      await downloadExportFile(item.fileId, projectKey, item.fileName);
    } catch {
      toast({
        title: t("EXPORT_HISTORY.DOWNLOAD_FAILED"),
        description: item.fileName,
        variant: "destructive",
      });
    }
  };

  const columns = [
    { id: "fileName", label: t("EXPORT_HISTORY.COLUMN_FILE_NAME"), className: "" },
    { id: "status", label: t("EXPORT_HISTORY.COLUMN_STATUS"), className: "w-[150px] sm:w-[200px]" },
    { id: "format", label: t("EXPORT_HISTORY.COLUMN_FORMAT"), className: `w-[80px] ${WIDE_ONLY}` },
    {
      id: "languages",
      label: t("EXPORT_HISTORY.COLUMN_LANGUAGES"),
      className: `w-[100px] ${WIDE_ONLY}`,
    },
    {
      id: "modules",
      label: t("EXPORT_HISTORY.COLUMN_MODULES"),
      className: `w-[90px] ${WIDE_ONLY}`,
    },
    { id: "keys", label: t("EXPORT_HISTORY.COLUMN_KEYS"), className: `w-[70px] ${WIDE_ONLY}` },
    {
      id: "created",
      label: t("EXPORT_HISTORY.COLUMN_CREATED"),
      className: "w-[120px] sm:w-[190px]",
    },
    {
      id: "download",
      label: t("EXPORT_HISTORY.COLUMN_DOWNLOAD"),
      className: "w-[72px] text-center sm:w-[110px]",
    },
  ];

  const formatExportDate = (dateStr: string | undefined | null): string => {
    if (!dateStr) return "--";
    return new Date(dateStr).toLocaleString("en-US", {
      month: "short",
      day: "numeric",
      year: "numeric",
      hour: "numeric",
      minute: "2-digit",
    });
  };

  const renderLanguages = (languages: string[] | null | undefined) => {
    if (languages === undefined || languages === null) return "—";
    if (languages.length === 0) return t("EXPORT_HISTORY.ALL");
    return (
      <Tooltip>
        <TooltipTrigger asChild>
          <button
            type="button"
            className="cursor-default underline decoration-dotted underline-offset-2"
          >
            {languages.length}
          </button>
        </TooltipTrigger>
        <TooltipContent>{languages.join(", ")}</TooltipContent>
      </Tooltip>
    );
  };

  const renderModules = (moduleIds: string[] | null | undefined) => {
    if (moduleIds === undefined || moduleIds === null) return "—";
    return moduleIds.length === 0 ? t("EXPORT_HISTORY.ALL") : String(moduleIds.length);
  };

  const renderStatus = (item: IExportFileDetails) => {
    const status = statusOf(item);
    const chip = STATUS_CHIPS[status];
    const reason = status === "Failed" ? jobErrorText(item.errorCode, item.errorMessage) : null;
    return (
      <div className="flex min-w-0 flex-col gap-1">
        <Badge variant={chip.variant} className="w-fit gap-1 rounded-md px-2.5 py-0.5">
          {status === "InProgress" && (
            <Loader2 className="h-3 w-3 animate-spin" aria-hidden="true" />
          )}
          {t(chip.label)}
        </Badge>
        {reason && (
          <span className="line-clamp-2 text-xs text-muted-foreground" title={reason}>
            {reason}
          </span>
        )}
      </div>
    );
  };

  const renderEmpty = () => (
    <TableRow>
      <TableCell colSpan={columns.length}>
        <div className="flex flex-col items-center justify-center py-12 text-muted-foreground">
          <FileX className="mb-3 h-12 w-12 text-low-emphasis" strokeWidth={1.5} />
          {hasFilters ? (
            <p className="text-base font-medium text-medium-emphasis">
              {t("EXPORT_HISTORY.NO_MATCH")}
            </p>
          ) : (
            <>
              <p className="mb-1 text-base font-medium text-medium-emphasis">
                {t("EXPORT_HISTORY.EMPTY_TITLE")}
              </p>
              <p className="text-sm">{t("EXPORT_HISTORY.EMPTY_DESCRIPTION")}</p>
            </>
          )}
        </div>
      </TableCell>
    </TableRow>
  );

  const renderTableContent = () => {
    if (isLoadingExportHistory) {
      return Array.from({ length: pageSize }, (_, index) => (
        <TableRow key={`skeleton-${index}`}>
          <TableCell>
            <Skeleton className="h-5 w-[60%] rounded" />
          </TableCell>
          <TableCell>
            <Skeleton className="h-5 w-20 rounded" />
          </TableCell>
          {[0, 1, 2, 3].map((cell) => (
            <TableCell key={cell} className={WIDE_ONLY}>
              <Skeleton className="h-5 w-10 rounded" />
            </TableCell>
          ))}
          <TableCell>
            <Skeleton className="h-5 w-24 rounded" />
          </TableCell>
          <TableCell className="text-center">
            <Skeleton className="mx-auto h-10 w-10 rounded-md" />
          </TableCell>
        </TableRow>
      ));
    }
    if (totalCount === 0 || rows.length === 0) return renderEmpty();

    return rows.map((item: IExportFileDetails) => {
      const isReady = statusOf(item) === "Ready";
      return (
        <TableRow key={item.fileId}>
          <TableCell className="truncate" title={item.fileName || undefined}>
            {item.fileName || "--"}
          </TableCell>
          <TableCell>{renderStatus(item)}</TableCell>
          <TableCell className={WIDE_ONLY}>
            {item.outputType ? item.outputType.toUpperCase() : "—"}
          </TableCell>
          <TableCell className={WIDE_ONLY}>{renderLanguages(item.languages)}</TableCell>
          <TableCell className={WIDE_ONLY}>{renderModules(item.moduleIds)}</TableCell>
          <TableCell className={WIDE_ONLY}>
            {typeof item.keyCount === "number" ? item.keyCount : "—"}
          </TableCell>
          <TableCell className="whitespace-nowrap">{formatExportDate(item.createDate)}</TableCell>
          <TableCell className="text-center">
            <Button
              onClick={(e) => {
                e.stopPropagation();
                void downloadSelectedFile(item);
              }}
              variant="ghost"
              className="h-10 w-10 p-0"
              disabled={!isReady}
              aria-label={t("EXPORT_HISTORY.DOWNLOAD_FILE", { fileName: item.fileName })}
            >
              <Download width={20} height={20} aria-hidden="true" />
            </Button>
          </TableCell>
        </TableRow>
      );
    });
  };

  return (
    <div className="flex flex-col gap-5">
      <LocalizationBreadcrumb />

      <div className="flex items-center gap-3">
        <Button variant="ghost" size="icon" onClick={() => window.history.back()}>
          <ArrowLeft className="h-4 w-4" />
        </Button>
        <h1 className="text-2xl font-semibold">{t("EXPORT_HISTORY.PAGE_TITLE")}</h1>
      </div>

      <div aria-live="polite" role="status" className="sr-only">
        {announcement}
      </div>

      <Card>
        {/* Always shown, so a search or date that matches nothing can be changed (C15). */}
        <ExportHistoryFilters
          onChange={(next) => {
            setFilters({
              searchText: next.search ?? "",
              startDate: next.startDate ?? "",
              endDate: next.endDate ?? "",
            });
            setPageNumber(0);
          }}
        />

        <TooltipProvider>
          <ScrollArea className="h-[calc(100vh-370px)] pr-2">
            <Table className="table-fixed text-sm">
              <TableHeader>
                <TableRow>
                  {columns.map((c) => (
                    <TableHead key={c.id} className={c.className}>
                      {c.label}
                    </TableHead>
                  ))}
                </TableRow>
              </TableHeader>
              <TableBody>{renderTableContent()}</TableBody>
            </Table>
          </ScrollArea>
        </TooltipProvider>
        <div className="mt-4 flex items-center justify-end">
          {!isLoadingExportHistory && exportHistoryData && totalCount > pageSize && (
            <Pagination
              page={pageNumber}
              pageSize={pageSize}
              totalCount={totalCount}
              onChange={(page: number) => setPageNumber(page)}
            />
          )}
        </div>
      </Card>
    </div>
  );
};
