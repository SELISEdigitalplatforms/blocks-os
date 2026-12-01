import {
  lazy,
  Suspense,
  useCallback,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
  Fragment,
  type ReactNode,
  type RefObject,
} from "react";
import { useNavigate } from "react-router";
import { useQueryState } from "nuqs";
import { v4 as uuidv4 } from "uuid";
import { useScopedPath, useProjectStore } from "@seliseblocks/genesis-os";
import { flexRender, getCoreRowModel, useReactTable } from "@tanstack/react-table";
import { useQueryClient } from "@tanstack/react-query";
import type { OnChangeFn, Row, RowSelectionState } from "@tanstack/react-table";
import {
  AlertTriangle,
  EllipsisVertical,
  FolderInput,
  FolderOutput,
  History,
  PencilLine,
  Plus,
  Rocket,
  SearchX,
  Settings2,
  Trash,
  Wand,
  Languages,
  X,
  CircleAlert,
  LoaderCircle,
  type LucideIcon,
} from "lucide-react";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/modules/localization/components/shared/tooltip/tooltip";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import {
  Tabs,
  TabsContent,
  TabsList,
  TabsTrigger,
  underlineTabsListClass,
  underlineTabTriggerClass,
} from "@/components/ui-kits/tabs/tabs";
import {
  LanguageTableToolbar,
  useKeysFilterQueryParams,
  useKeysSortQueryParams,
} from "@/modules/localization/components/language-table-toolbar/language-table-toolbar";
import AutoTranslate from "@/modules/localization/components/modals/auto-translate/auto-translate";
import ExportKey from "@/modules/localization/components/modals/export-key/export-key";
import {
  useDeleteLanguageKey,
  useDeleteLanguageKeys,
  useGenerateUilmFile,
  useGetLanguageModules,
  useGetLanguages,
  useTranslateKey,
  useTranslateKeyWithPolling,
  useTranslateLanguageKeys,
} from "@/modules/localization/hooks/use-language-manager";
import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";
import {
  useLanguageViewStore,
  updateLanguageViewTenantId,
} from "@/modules/localization/store/use-language-view-store";
import { shortGuidGenerator } from "@/components/create-project/utils";
import ImportFileModal from "../../components/import-language-file/import-file-modal";
import LocalizationTimeline from "../localization-timeline/localization-timeline";
import { useNotificationListener } from "@/modules/localization/notification";
import { Pagination } from "@/modules/localization/components/shared/pagination/pagination";
import ConfirmationModal from "@/modules/localization/components/shared/confirmation-modal/confirmation-modal";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import type {
  IBaseMutationResponse,
  IBlocksLanguageKey,
  ILanguageConfig,
} from "@/modules/localization/models/language";
import { toast } from "@/hooks/use-toast";
import {
  FilterControls,
  type SortValue,
} from "@/modules/localization/components/shared/filter-toolbar";
import { InlineKeyDetails } from "./components/inline-key-details";
import { DuplicateKeysChips } from "./components/duplicate-keys-chips";
import { BulkEditKeysDialog } from "./components/bulk-edit-keys-dialog";
import { useLanguageTableColumns } from "./hooks/use-language-table-columns";
import { useLanguageKeysQueries } from "./hooks/use-language-keys-queries";
import { useLanguageViewPreferenceSync } from "@/modules/localization/hooks/use-language-view-preference-sync";
import {
  getImportFileLabel,
  useLanguageImportProgress,
  type LanguageImportProgress,
} from "./hooks/use-language-import-progress";
import {
  areAllRowsSelected,
  BULK_KEY_SET_CHANGED,
  BULK_TOO_MANY_KEYS,
  getBulkKeyTargetError,
  getDeleteKeyErrorMessage,
  getDeleteKeysErrorMessage,
  getKeyListErrorCode,
  getPageSizeOptions,
  getResourceSearchFilters,
  getSelectedKeysLabel,
  getSelectedRowIds,
  getStickyBodyCellClassName,
  getStickyHeaderClassName,
  getStretchedColumnWidths,
  getUpdatedExclusions,
  KEY_LIST_QUERY_TIMEOUT,
  MAX_BULK_KEY_SELECTION,
  parseResourceSearch,
  TABLE_ROW_HEIGHT_ESTIMATE,
  toKeyPageSize,
  updateResourceSearchValue,
  withoutRow,
  withRowsSelected,
} from "./language-table.utils";
import { tStatic, useT, type TFunction } from "@seliseblocks/genesis-os/i18n";

const LOCALIZATION_LANGUAGE_TABLE_MODULE = "localization.language-table";
const COMMON_DELETE = "common:DELETE";
const COMMON_CANCEL = "common:CANCEL";
const LANGUAGE_TABLE_TRANSLATE = "LANGUAGE_TABLE.TRANSLATE";
const COMMON_SUCCESS = "common:SUCCESS";

// The virtualizer is only needed in the All view, so it stays out of the main bundle.
const VirtualKeyRows = lazy(() => import("./components/virtual-key-rows"));

/** Skeleton rows are capped so a large page size doesn't mount (and reserve height for) hundreds of rows. */
const MAX_SKELETON_ROWS = 20;
const CURSOR_RESET_ERROR_CODES = new Set(["CURSOR_MISMATCH", "INVALID_CURSOR"]);
/** Fixed ids for the placeholder rows, so a loading table keeps the same rows between renders. */
const SKELETON_ROW_IDS = Array.from(
  { length: MAX_SKELETON_ROWS },
  (_, row) => `skeleton-row-${row}`,
);

const getTableSkeletonClassName = (columnId: string) => {
  if (columnId === "select") return "h-4 w-4 rounded";
  if (columnId === "keyName") return "h-5 w-[150px] rounded md:w-[200px]";
  if (columnId === "moduleId") return "h-5 w-24 rounded sm:w-[150px]";
  if (columnId.startsWith("resources_")) {
    return "h-5 w-[300px] rounded md:w-[200px]";
  }
  if (columnId === "createDate" || columnId === "lastUpdateDate") {
    return "h-5 w-[150px] rounded";
  }
  if (columnId === "actions") return "h-5 w-5 rounded";
  return "h-5 w-24 rounded";
};

const getTableColumnClassName = (columnId: string) => {
  if (columnId === "select") return "w-8";
  if (columnId === "keyName") return "w-[332px] md:w-[232px]";
  if (columnId === "moduleId") return "w-32 sm:w-[182px]";
  if (columnId.startsWith("resources_")) return "w-[332px] md:w-[232px]";
  if (columnId === "createDate") return "w-[182px]";
  if (columnId === "lastUpdateDate") return "w-[220px]";
  if (columnId === "actions") return "w-12";
  return "w-36";
};

/** Header and card-toolbar buttons: 36px, 8px radius, the artboard's secondary button. */
const HEADER_BUTTON_CLASS =
  "h-9 gap-2 rounded-lg border-border-default bg-card px-3.5 text-[13px] font-semibold text-high-emphasis shadow-none hover:bg-surface-warm";
const PAGE_TAB_TRIGGER_CLASS = `${underlineTabTriggerClass} min-h-10 whitespace-nowrap pb-2.5 text-[13px] font-semibold data-[state=active]:text-high-emphasis`;
const COLUMN_SEARCH_CLASS = "h-7 w-full rounded-lg border-border-default bg-card text-xs";

type KeysFilterQueryParams = ReturnType<typeof useKeysFilterQueryParams>["queryParams"];

const hasActiveKeyFilters = (
  queryParams: KeysFilterQueryParams,
  resourceSearchFilterCount: number,
) =>
  Boolean(
    queryParams.search ||
    (queryParams.moduleIds && queryParams.moduleIds.length > 0) ||
    (queryParams.missingLanguages && queryParams.missingLanguages.length > 0) ||
    queryParams.createStartDate ||
    queryParams.createEndDate ||
    queryParams.lastUpdateStartDate ||
    queryParams.lastUpdateEndDate ||
    queryParams.duplicates ||
    queryParams.glossaryIssues ||
    resourceSearchFilterCount > 0,
  );

const getDefaultLanguageCode = (languages: ILanguageConfig[] | undefined) => {
  if (!languages) return "en-US";
  const defaultLang = languages.find((lang) => lang.isDefault);
  return defaultLang?.languageCode ?? "en-US";
};

/** Rows the current page should show: a full page, fewer on the last page, at least one. */
const getExpectedRowCount = (totalCount: number, pageNumber: number, pageSize: number) =>
  totalCount > 0 ? Math.max(Math.min(totalCount - pageNumber * pageSize, pageSize), 1) : pageSize;

/** How many rows to expect on screen, and how many placeholder rows to show while loading. */
const getRowCountTargets = (
  isAllView: boolean,
  totalCount: number,
  pageNumber: number,
  pageSize: number,
) => {
  const expectedRowCount = getExpectedRowCount(totalCount, isAllView ? 0 : pageNumber, pageSize);
  return {
    expectedRowCount,
    skeletonRowCount: isAllView ? MAX_SKELETON_ROWS : Math.min(expectedRowCount, MAX_SKELETON_ROWS),
  };
};

const getSelectAllLabel = (isAllView: boolean, loadedCount: number) =>
  isAllView
    ? tStatic(LOCALIZATION_LANGUAGE_TABLE_MODULE, "LANGUAGE_TABLE.SELECT_ALL_LOADED", {
        count: loadedCount,
      })
    : undefined;

/** Where the paged table and the All view differ: scrolling, sticky header, row count and footer. */
const getKeyTableLayout = ({
  isAllView,
  minHeight,
  allViewRowCount,
  pageNumber,
  pagedPageSize,
  totalCount,
}: {
  isAllView: boolean;
  minHeight: number;
  allViewRowCount: number;
  pageNumber: number;
  pagedPageSize: number;
  totalCount: number;
}) => ({
  viewportClassName: `language-table-scrollbar w-full ${isAllView ? "overflow-auto" : "overflow-x-auto"} @container [&>div]:overflow-visible`,
  viewportStyle: isAllView
    ? { maxHeight: "calc(100dvh - 280px)", minHeight: "320px" }
    : { minHeight: `${minHeight}px` },
  ariaRowCount: isAllView ? allViewRowCount : undefined,
  headerClassName: isAllView ? "sticky top-0 z-20" : undefined,
  paginationPage: isAllView ? 0 : pageNumber,
  // In the All view the select shows its "All (n)" option, which is the total.
  paginationPageSize: isAllView ? totalCount : pagedPageSize,
  paginationMode: isAllView ? ("all" as const) : ("paged" as const),
});

const showErrorToast = (description: string) => {
  toast({
    variant: "destructive",
    title: tStatic(LOCALIZATION_LANGUAGE_TABLE_MODULE, "common:ERROR"),
    description,
  });
};

/**
 * Runs a key action and reports it: a success toast and `onSuccess` when the server accepts it,
 * otherwise an error toast built from the returned errors or from what was thrown.
 */
async function runKeyAction({
  request,
  success,
  onSuccess,
  describeErrors,
  describeException,
  onException,
}: {
  request: () => Promise<IBaseMutationResponse | undefined>;
  success: { title: string; description: string };
  onSuccess: () => void;
  describeErrors: (errors: unknown) => string;
  describeException: (error: unknown) => string;
  onException?: (error: unknown) => void;
}) {
  try {
    const res = await request();
    if (res?.isSuccess) {
      toast({
        variant: "success",
        title: success.title,
        description: success.description,
      });
      onSuccess();
    } else {
      showErrorToast(describeErrors(res?.errors));
    }
  } catch (error) {
    showErrorToast(describeException(error));
    onException?.(error);
  }
}

const stringifyError = (error: unknown) => JSON.stringify(error);

// Returns a new Set so React state updaters see a changed reference.
const addKeysToSet = (keys: Set<string>, keyIds: Iterable<string>) => {
  const next = new Set(keys);
  for (const keyId of keyIds) next.add(keyId);
  return next;
};

const removeKeysFromSet = (keys: Set<string>, keyIds: Iterable<string>) => {
  const next = new Set(keys);
  for (const keyId of keyIds) next.delete(keyId);
  return next;
};

function LanguageTableEmptyState({
  hasActiveFilters,
  isGlossaryIssuesFilterOn,
  importProgress,
}: Readonly<{
  hasActiveFilters: boolean;
  isGlossaryIssuesFilterOn: boolean;
  importProgress: LanguageImportProgress | null;
}>) {
  const { t } = useT(LOCALIZATION_LANGUAGE_TABLE_MODULE);
  if (isGlossaryIssuesFilterOn && !importProgress) {
    return (
      <EmptyStateMessage icon={AlertTriangle} title={t("LANGUAGE_TABLE.NO_GLOSSARY_ISSUES")} />
    );
  }

  if (hasActiveFilters && !importProgress) {
    return (
      <EmptyStateMessage
        icon={SearchX}
        title={t("LANGUAGE_TABLE.NO_MATCHING_KEYS")}
        hint={t("LANGUAGE_TABLE.NO_MATCHING_KEYS_HINT")}
      />
    );
  }

  if (importProgress) {
    return <ImportProgressState importProgress={importProgress} />;
  }

  return (
    <EmptyStateMessage
      icon={Languages}
      title={t("LANGUAGE_TABLE.NO_KEYS_YET")}
      hint={t("LANGUAGE_TABLE.NO_KEYS_YET_HINT")}
    />
  );
}

/** The table's empty state: an icon tile over a title and an optional hint, centred in the card. */
function EmptyStateMessage({
  icon: Icon,
  title,
  hint,
}: Readonly<{ icon: LucideIcon; title: string; hint?: string }>) {
  return (
    <div className="flex min-h-[280px] flex-col items-center justify-center gap-3 px-4 py-12 text-center">
      <span className="flex h-10 w-10 items-center justify-center rounded-lg bg-surface-warm text-muted-foreground">
        <Icon className="h-5 w-5" aria-hidden="true" />
      </span>
      <div className="max-w-md space-y-1">
        <p className="text-sm font-semibold text-high-emphasis">{title}</p>
        {hint && <p className="text-[13px] text-muted-foreground">{hint}</p>}
      </div>
    </div>
  );
}

/** Renders the part of a translated text between `<0>` and `</0>` in bold. */
const withBoldPart = (text: string) => {
  const match = /^(.*)<0>(.*)<\/0>(.*)$/s.exec(text);
  if (!match) return text;
  return (
    <>
      {match[1]}
      <strong>{match[2]}</strong>
      {match[3]}
    </>
  );
};

const getBulkEditDisabledReason = (
  isAllMatchingSelected: boolean,
  hasUnloadedSelectedKeys: boolean,
  t: TFunction,
): string | undefined => {
  if (isAllMatchingSelected) return t("LANGUAGE_TABLE.BULK_EDIT_MATCHING");
  if (hasUnloadedSelectedKeys) return t("LANGUAGE_TABLE.BULK_EDIT_LOADED_ONLY");
  return undefined;
};

/** A bulk action that may be disabled; the reason shows on hover and keyboard focus. */
function BulkActionReason({
  reason,
  children,
}: Readonly<{ reason?: string; children: ReactNode }>) {
  const reasonId = useId();
  if (!reason) return children;
  return (
    <TooltipProvider>
      <Tooltip>
        <span className="relative inline-flex rounded-sm">
          {children}
          <TooltipTrigger
            type="button"
            aria-disabled="true"
            aria-label={reason}
            aria-describedby={reasonId}
            className="absolute inset-0 z-10 cursor-not-allowed rounded-sm bg-transparent focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
          />
        </span>
        <TooltipContent>{reason}</TooltipContent>
      </Tooltip>
      <span id={reasonId} className="sr-only">
        {reason}
      </span>
    </TooltipProvider>
  );
}

interface BulkSelectionBarProps {
  selectedCount: number;
  selectedKeysCount: number;
  isAllMatchingSelected: boolean;
  isAllView: boolean;
  allViewTotalCount: number;
  canEscalateToAllMatching: boolean;
  isAllMatchingOverLimit: boolean;
  overLimitText: string;
  isBulkActionPending: boolean;
  bulkEditDisabledReason?: string;
  bulkActionLimitReason?: string;
  onClearSelection: () => void;
  onSelectAllMatching: () => void;
  onSelectLoadedOnly: () => void;
  onBulkEdit: () => void;
  onBulkTranslate: () => void;
  onBulkDelete: () => void;
}

const BULK_SECONDARY_BUTTON_CLASS =
  "h-8 rounded-lg border-border-default bg-card px-3 text-[13px] font-semibold text-high-emphasis shadow-none hover:bg-surface-warm";

function BulkSelectionBar({
  selectedCount,
  selectedKeysCount,
  isAllMatchingSelected,
  isAllView,
  allViewTotalCount,
  canEscalateToAllMatching,
  isAllMatchingOverLimit,
  overLimitText,
  isBulkActionPending,
  bulkEditDisabledReason,
  bulkActionLimitReason,
  onClearSelection,
  onSelectAllMatching,
  onSelectLoadedOnly,
  onBulkEdit,
  onBulkTranslate,
  onBulkDelete,
}: Readonly<BulkSelectionBarProps>) {
  const { t } = useT(LOCALIZATION_LANGUAGE_TABLE_MODULE);
  if (selectedCount <= 0) return null;
  const totalForLabel = isAllView ? allViewTotalCount : undefined;
  const selectionLabel = isAllMatchingSelected
    ? withBoldPart(
        t("LANGUAGE_TABLE.ALL_MATCHING_SELECTED", {
          count: selectedCount,
          formatted: selectedCount.toLocaleString(),
        }),
      )
    : getSelectedKeysLabel(selectedKeysCount, totalForLabel);

  return (
    <div className="flex flex-wrap items-center justify-between gap-2 border-t border-primary/20 bg-primary/10 px-3 py-2 sm:px-4">
      <div className="flex flex-wrap items-center gap-x-2 gap-y-1">
        <Button
          type="button"
          size="icon"
          variant="ghost"
          className="h-8 w-8 shrink-0 rounded-lg text-medium-emphasis hover:bg-primary/10 hover:text-high-emphasis"
          aria-label={t("LANGUAGE_TABLE.CLEAR_SELECTION")}
          title={t("LANGUAGE_TABLE.CLEAR_SELECTION")}
          onClick={onClearSelection}
        >
          <X className="h-4 w-4" />
        </Button>
        <span
          className="text-[13px] font-semibold text-high-emphasis tabular-nums"
          aria-live="polite"
        >
          {selectionLabel}
        </span>
        {canEscalateToAllMatching && !isAllMatchingOverLimit && (
          <Button
            type="button"
            variant="link"
            size="xs"
            className="h-auto p-0 text-[13px] font-semibold"
            disabled={isBulkActionPending}
            onClick={onSelectAllMatching}
          >
            {t("LANGUAGE_TABLE.SELECT_ALL_MATCHING", {
              count: allViewTotalCount,
              formatted: allViewTotalCount.toLocaleString(),
            })}
          </Button>
        )}
        {canEscalateToAllMatching && isAllMatchingOverLimit && (
          <span className="text-[13px] text-muted-foreground">{overLimitText}</span>
        )}
        {isAllMatchingSelected && (
          <Button
            type="button"
            variant="link"
            size="xs"
            className="h-auto p-0 text-[13px] font-semibold"
            disabled={isBulkActionPending}
            onClick={onSelectLoadedOnly}
          >
            {t("LANGUAGE_TABLE.SELECT_LOADED_ONLY")}
          </Button>
        )}
      </div>
      <div className="flex items-center gap-2">
        <BulkActionReason reason={bulkEditDisabledReason}>
          <Button
            size="sm"
            variant="default"
            className="h-8 rounded-lg px-3 text-[13px] font-semibold shadow-none"
            disabled={!!bulkEditDisabledReason || isBulkActionPending}
            onClick={onBulkEdit}
          >
            <PencilLine className="h-4 w-4 lg:mr-1" />
            <span className="sr-only lg:not-sr-only">{t("LANGUAGE_TABLE.BULK_EDIT")}</span>
          </Button>
        </BulkActionReason>
        <BulkActionReason reason={bulkActionLimitReason}>
          <Button
            size="sm"
            variant="outline"
            disabled={!!bulkActionLimitReason || isBulkActionPending}
            onClick={onBulkTranslate}
            className={BULK_SECONDARY_BUTTON_CLASS}
          >
            <Languages className="lg:mr-1 h-4 w-4" />
            <span className="sr-only lg:not-sr-only">{t(LANGUAGE_TABLE_TRANSLATE)}</span>
          </Button>
        </BulkActionReason>
        <BulkActionReason reason={bulkActionLimitReason}>
          <Button
            size="sm"
            variant="outline"
            disabled={!!bulkActionLimitReason || isBulkActionPending}
            onClick={onBulkDelete}
            className={`${BULK_SECONDARY_BUTTON_CLASS} text-danger-ink hover:bg-rose-soft hover:text-danger-ink`}
          >
            <Trash className="lg:mr-1 h-4 w-4" />
            <span className="sr-only lg:not-sr-only">{t(COMMON_DELETE)}</span>
          </Button>
        </BulkActionReason>
      </div>
    </div>
  );
}

function AllViewLoadError({ onRetry }: Readonly<{ onRetry: () => void }>) {
  const { t } = useT(LOCALIZATION_LANGUAGE_TABLE_MODULE);
  return (
    <div className="flex items-center justify-center gap-3">
      <span className="text-[13px] text-muted-foreground">
        {t("LANGUAGE_TABLE.LOAD_MORE_FAILED")}
      </span>
      <Button variant="outline" size="sm" className="h-8 rounded-lg" onClick={onRetry}>
        {t("common:RETRY")}
      </Button>
    </div>
  );
}

function ImportProgressState({
  importProgress,
}: Readonly<{
  importProgress: LanguageImportProgress;
}>) {
  const { t } = useT(LOCALIZATION_LANGUAGE_TABLE_MODULE);
  const isFailed = importProgress.status === "failed";
  const isDelayed = importProgress.status === "delayed";
  const isFinalizing = importProgress.status === "finalizing";
  const isProcessing = !isFailed && !isDelayed;

  const getImportTitle = () => {
    if (isFailed) return t("LANGUAGE_TABLE.IMPORT_FAILED_TITLE");
    if (isDelayed) return t("LANGUAGE_TABLE.IMPORT_DELAYED_TITLE");
    if (isFinalizing) return t("LANGUAGE_TABLE.IMPORT_FINALIZING_TITLE");
    return t("LANGUAGE_TABLE.IMPORT_PROCESSING_TITLE");
  };

  const getImportDescription = () => {
    if (isFailed) return t("LANGUAGE_TABLE.IMPORT_FAILED_DESCRIPTION");
    if (isDelayed) return t("LANGUAGE_TABLE.IMPORT_DELAYED_DESCRIPTION");
    if (isFinalizing) return t("LANGUAGE_TABLE.IMPORT_FINALIZING_DESCRIPTION");
    return t("LANGUAGE_TABLE.IMPORT_PROCESSING_DESCRIPTION");
  };

  const title = getImportTitle();
  const description = getImportDescription();

  return (
    <div
      className="flex min-h-[280px] flex-col items-center justify-center gap-3 px-4 py-12"
      aria-live="polite"
      aria-busy={isProcessing}
    >
      <div
        className={`flex h-10 w-10 items-center justify-center rounded-lg ${isFailed ? "bg-rose-soft text-danger-ink" : "bg-primary/10 text-primary"}`}
      >
        {isFailed ? (
          <CircleAlert className="h-5 w-5" aria-hidden="true" />
        ) : (
          <LoaderCircle className="h-5 w-5 animate-spin" aria-hidden="true" />
        )}
      </div>
      <div className="max-w-xl space-y-1 text-center">
        <p className="text-sm font-semibold text-high-emphasis">{title}</p>
        <p className="text-[13px] text-muted-foreground">{description}</p>
      </div>
      <p
        className="max-w-xs truncate font-mono text-xs text-muted-foreground"
        title={getImportFileLabel(importProgress.fileNames)}
      >
        {getImportFileLabel(importProgress.fileNames)}
      </p>
    </div>
  );
}

interface LanguageTableRowsProps {
  isAllView: boolean;
  showLoadingSkeleton: boolean;
  rows: Row<IBlocksLanguageKey>[];
  renderSkeletonRows: () => ReactNode;
  renderKeyRow: (row: Row<IBlocksLanguageKey>, ariaRowIndex?: number) => ReactNode;
  scrollElementRef: RefObject<HTMLDivElement | null>;
  headerRef: RefObject<HTMLTableSectionElement | null>;
  headerRowCount: number;
  colSpan: number;
  headCursor: string | number | null | undefined;
  hasNextPage: boolean;
  isFetchingNextPage: boolean;
  isFetchNextPageError: boolean;
  isAllViewError: boolean;
  onLoadMore: () => void;
  onBackToTop: () => void;
  onRefetchAllView: () => void;
  hasActiveFilters: boolean;
  isGlossaryIssuesFilterOn: boolean;
  importProgress: LanguageImportProgress | null;
}

function LanguageTableRows({
  isAllView,
  showLoadingSkeleton,
  rows,
  renderSkeletonRows,
  renderKeyRow,
  scrollElementRef,
  headerRef,
  headerRowCount,
  colSpan,
  headCursor,
  hasNextPage,
  isFetchingNextPage,
  isFetchNextPageError,
  isAllViewError,
  onLoadMore,
  onBackToTop,
  onRefetchAllView,
  hasActiveFilters,
  isGlossaryIssuesFilterOn,
  importProgress,
}: Readonly<LanguageTableRowsProps>) {
  if (isAllView && !showLoadingSkeleton && rows.length > 0) {
    return (
      <Suspense fallback={<TableBody>{renderSkeletonRows()}</TableBody>}>
        <VirtualKeyRows
          rows={rows}
          scrollElementRef={scrollElementRef}
          headerRef={headerRef}
          headerRowCount={headerRowCount}
          colSpan={colSpan}
          renderKeyRow={renderKeyRow}
          headCursor={headCursor}
          hasNextPage={hasNextPage}
          isFetchingNextPage={isFetchingNextPage}
          isFetchNextPageError={isFetchNextPageError}
          onLoadMore={onLoadMore}
          onBackToTop={onBackToTop}
          loadError={<AllViewLoadError onRetry={onLoadMore} />}
        />
      </Suspense>
    );
  }

  if (showLoadingSkeleton) return <TableBody>{renderSkeletonRows()}</TableBody>;
  if (rows.length > 0) {
    return (
      <TableBody>
        {rows.map((row) => <Fragment key={row.id}>{renderKeyRow(row)}</Fragment>)}
      </TableBody>
    );
  }

  return (
    <TableBody>
      <TableRow>
        <TableCell colSpan={colSpan} className="h-24 text-center">
          {isAllView && isAllViewError ? (
            <AllViewLoadError onRetry={onRefetchAllView} />
          ) : (
            <LanguageTableEmptyState
              hasActiveFilters={hasActiveFilters}
              isGlossaryIssuesFilterOn={isGlossaryIssuesFilterOn}
              importProgress={importProgress}
            />
          )}
        </TableCell>
      </TableRow>
    </TableBody>
  );
}

export function LanguageTable() {
  "use no memo";

  const { t } = useT(LOCALIZATION_LANGUAGE_TABLE_MODULE);
  const translationsHeadingId = useId();
  const {
    selectedLanguages,
    setSelectedLanguages,
    toggleLanguage: toggleLanguageInStore,
    selectedOptionalColumns,
    toggleOptionalColumn,
    isHydrated,
    hasStoredViewSettings,
  } = useLanguageViewStore();
  const { queryParams, setQueryParams } = useKeysFilterQueryParams();
  const { sortQueryParams, setSortQueryParams, reset: sortReset } = useKeysSortQueryParams();

  const handleSortChange = useCallback(
    (sort: SortValue) => {
      setSortQueryParams(sort);
      setQueryParams((prev) => ({
        ...prev,
        pageNumber: 0,
      }));
    },
    [setQueryParams, setSortQueryParams],
  );

  const selectedLanguagesRef = useRef(selectedLanguages);
  selectedLanguagesRef.current = selectedLanguages;

  const resourceSearchMap = useMemo(
    () => parseResourceSearch(queryParams.resourceSearch),
    [queryParams.resourceSearch],
  );

  const resourceSearchFilters = useMemo(
    () => getResourceSearchFilters(resourceSearchMap),
    [resourceSearchMap],
  );

  const updateResourceSearch = useCallback(
    (culture: string, searchText: string) => {
      setQueryParams((prev) => ({
        ...prev,
        resourceSearch: updateResourceSearchValue(prev.resourceSearch, culture, searchText),
        pageNumber: 0,
      }));
    },
    [setQueryParams],
  );

  const keySearch = queryParams.search || "";

  const hasActiveFilters = hasActiveKeyFilters(queryParams, resourceSearchFilters.length);

  const updateKeySearch = useCallback(
    (value: string) => {
      setQueryParams((prev) => ({
        ...prev,
        search: value,
        pageNumber: 0,
      }));
    },
    [setQueryParams],
  );

  const {
    isAllView,
    pagedPageSize,
    createDateRange,
    lastUpdateDateRange,
    allViewQuery,
    allViewKeys,
    allViewTotalCount,
    allViewFilter,
    pagedData: blocksLanguageKeyData,
    isLoading,
    isFetching,
    isPlaceholderData,
    currentTotalCount,
    refetchLanguageKeys,
    showDuplicatesTruncatedNote,
    glossaryIssueCount,
  } = useLanguageKeysQueries({ queryParams, sortQueryParams, resourceSearchFilters });

  const {
    progress: importProgress,
    isSyncingModules,
    onImportStarted,
    onImportRequestFailed,
  } = useLanguageImportProgress({
    totalCount: currentTotalCount,
    refetch: refetchLanguageKeys,
  });

  const { isLoading: isLanguageModulesLoading, data: languageModules } = useGetLanguageModules();
  const { data: languageListData } = useGetLanguages();

  const defaultLanguageCode = useMemo(
    () => getDefaultLanguageCode(languageListData),
    [languageListData],
  );

  const navigate = useNavigate();
  const scoped = useScopedPath();
  const [isExportDialogOpen, setIsExportDialogOpen] = useState(false);
  const [isImportDialogOpen, setIsImportDialogOpen] = useState(false);
  const [isAutoTranslateDialogOpen, setIsAutoTranslateDialogOpen] = useState(false);
  const [tabId, setTabId] = useQueryState("languageActivity", {
    defaultValue: "keys",
  });
  const { isPending, mutateAsync } = useGenerateUilmFile();
  const [isDeleteDialogOpen, setIsDeleteDialogOpen] = useState(false);
  const [isPublishChangesDialogOpen, setIsPublishChangesDialogOpen] = useState(false);
  const [selectedLanguageKeyId, setSelectedLanguageKeyId] = useState<string | null>(null);
  const { isPending: isDeleteLanguageKeyPending, mutateAsync: deleteAsync } =
    useDeleteLanguageKey();
  const { isPending: isTranslatingKey, mutateAsync: translateKeyAsync } = useTranslateKey();
  const [isTranslateDialogOpen, setIsTranslateDialogOpen] = useState(false);
  const [pollingKeyId, setPollingKeyId] = useState<string | null>(null);
  const [translatingKeys, setTranslatingKeys] = useState<Set<string>>(new Set());
  const [rowSelectionState, setRowSelectionState] = useState<RowSelectionState>({});
  // In the All view, while every loaded row is selected, the rows of later chunks are selected as
  // they load, so select-all keeps covering the list while scrolling.
  const isSelectingAllLoadedRef = useRef(false);
  // "Select all N matching": bulk Delete and Translate send the All view's filter instead of IDs,
  // and the rows unticked meanwhile are sent as exclusions.
  const [isAllMatchingSelected, setIsAllMatchingSelected] = useState(false);
  const [excludedKeyIds, setExcludedKeyIds] = useState<ReadonlySet<string>>(() => new Set());
  const leaveAllMatching = useCallback(() => {
    setIsAllMatchingSelected(false);
    setExcludedKeyIds((current) => (current.size > 0 ? new Set() : current));
  }, []);
  const setRowSelection = useCallback<OnChangeFn<RowSelectionState>>(
    (updater) => {
      const next = typeof updater === "function" ? updater(rowSelectionState) : updater;
      if (isAllMatchingSelected && Object.keys(next).length === 0) {
        leaveAllMatching();
      } else if (isAllMatchingSelected) {
        setExcludedKeyIds((current) =>
          getUpdatedExclusions(
            current,
            allViewKeys.map((key) => key.itemId),
            rowSelectionState,
            next,
          ),
        );
      }
      isSelectingAllLoadedRef.current =
        isAllView &&
        areAllRowsSelected(
          allViewKeys.map((key) => key.itemId),
          next,
        );
      setRowSelectionState(next);
    },
    [rowSelectionState, isAllView, allViewKeys, isAllMatchingSelected, leaveAllMatching],
  );
  const [isBulkDeleteDialogOpen, setIsBulkDeleteDialogOpen] = useState(false);
  const [isBulkTranslateDialogOpen, setIsBulkTranslateDialogOpen] = useState(false);
  const [isBulkEditDialogOpen, setIsBulkEditDialogOpen] = useState(false);
  const [expandedRowId, setExpandedRowId] = useState<string | null>(null);
  const { isPending: isBulkDeletingKeys, mutateAsync: bulkDeleteAsync } = useDeleteLanguageKeys();
  const { isPending: isBulkTranslatingKeys, mutateAsync: bulkTranslateAsync } =
    useTranslateLanguageKeys();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  // The view is kept per user and project on the blocks-os server; the cookie is this browser's copy.
  const isViewPreferenceSettled = useLanguageViewPreferenceSync(tenantId);

  // Poll for translation completion when a key translation is in progress
  useTranslateKeyWithPolling(pollingKeyId || "", tenantId, () => {
    if (pollingKeyId) {
      setTranslatingKeys((prev) => {
        const next = new Set(prev);
        next.delete(pollingKeyId);
        return next;
      });
    }
    setPollingKeyId(null);
  });

  // Listen for translate-all completion notification to clear translatingKeys
  useNotificationListener("translate-all", () => {
    setTranslatingKeys(new Set());
  });

  // Track the previous tenantId to detect actual project changes
  const prevTenantIdRef = useRef<string | null>(null);

  // Handle project changes - update tenantId and rehydrate for the new tenant
  useEffect(() => {
    if (!tenantId) return;

    const prevTenantId = prevTenantIdRef.current;

    if (prevTenantId === null) {
      prevTenantIdRef.current = tenantId;
      updateLanguageViewTenantId(tenantId);
      return;
    }

    // If same project, no action needed
    if (prevTenantId === tenantId) {
      return;
    }

    // Different project - update tenantId and rehydrate
    prevTenantIdRef.current = tenantId;
    updateLanguageViewTenantId(tenantId);

    // Reset page number when switching projects
    setQueryParams((prev) => ({
      ...prev,
      pageNumber: 0,
    }));
  }, [tenantId, setQueryParams]);

  const deleteLanguageKeyModalData = {
    dialogTitle: t("LANGUAGE_TABLE.DELETE_KEY_TITLE"),
    dialogSubtitle: t("LANGUAGE_TABLE.DELETE_KEY_SUBTITLE"),
    confirmButton: t(COMMON_DELETE),
    cancelButton: t(COMMON_CANCEL),
  };

  const publishChangesModalData = {
    dialogTitle: t("LANGUAGE_TABLE.PUBLISH_TITLE"),
    dialogSubtitle: t("LANGUAGE_TABLE.PUBLISH_SUBTITLE"),
    confirmButton: t("LANGUAGE_TABLE.PUBLISH"),
    cancelButton: t(COMMON_CANCEL),
  };

  const translateKeyModalData = {
    dialogTitle: t("LANGUAGE_TABLE.TRANSLATE_KEY_TITLE"),
    dialogSubtitle: t("LANGUAGE_TABLE.TRANSLATE_KEY_SUBTITLE"),
    confirmButton: t(LANGUAGE_TABLE_TRANSLATE),
    cancelButton: t(COMMON_CANCEL),
  };

  const onDeleteClick = (itemId: string) => {
    setIsDeleteDialogOpen(true);
    setSelectedLanguageKeyId(itemId);
  };

  const onPublishChangesClick = () => {
    setIsPublishChangesDialogOpen(true);
  };

  const onTranslateClick = (itemId: string) => {
    setIsTranslateDialogOpen(true);
    setSelectedLanguageKeyId(itemId);
  };

  const onConfirmTranslate = async () => {
    if (!tenantId || !selectedLanguageKeyId) return;

    const payload = {
      keyId: selectedLanguageKeyId,
      messageCoRelationId: shortGuidGenerator(8),
      defaultLanguage: defaultLanguageCode,
    };

    await runKeyAction({
      request: () => translateKeyAsync(payload),
      success: {
        title: t("LANGUAGE_TABLE.PROCESSING_TRANSLATION"),
        description: t("LANGUAGE_TABLE.TRANSLATION_IN_PROGRESS"),
      },
      onSuccess: () => {
        setPollingKeyId(selectedLanguageKeyId);
        setTranslatingKeys((prev) => new Set(prev).add(selectedLanguageKeyId));
        setIsTranslateDialogOpen(false);
      },
      describeErrors: stringifyError,
      describeException: stringifyError,
    });
  };

  const onConfirmDelete = async () => {
    if (!tenantId || !selectedLanguageKeyId) {
      showErrorToast(t("LANGUAGE_TABLE.MISSING_IDENTIFIER"));
      return;
    }
    await runKeyAction({
      request: () => deleteAsync({ itemId: selectedLanguageKeyId }),
      success: {
        title: t(COMMON_SUCCESS),
        description: t("LANGUAGE_TABLE.DELETED_SUCCESSFULLY"),
      },
      onSuccess: () => {
        setIsDeleteDialogOpen(false);
        setRowSelectionState((current) => withoutRow(current, selectedLanguageKeyId));
      },
      describeErrors: getDeleteKeyErrorMessage,
      describeException: (error) =>
        error instanceof Error ? error.message : t("LANGUAGE_TABLE.UNEXPECTED_ERROR"),
    });
  };

  useEffect(() => {
    // Wait for the saved view too, so the defaults never overwrite it.
    if (!languageListData?.length || !isHydrated || !isViewPreferenceSettled) return;

    const current = selectedLanguagesRef.current;
    const availableLanguageCodes = languageListData.map((lang) => lang.languageCode);
    const validSelectedLanguages = current.filter((langCode) =>
      availableLanguageCodes.includes(langCode),
    );

    if (
      (!hasStoredViewSettings && current.length === 0) ||
      validSelectedLanguages.length !== current.length
    ) {
      const defaultLanguages = languageListData
        .filter((lang) => lang.isDefault)
        .map((lang) => lang.languageCode);
      setSelectedLanguages(defaultLanguages.length > 0 ? defaultLanguages : availableLanguageCodes);
    }
  }, [
    languageListData,
    setSelectedLanguages,
    tenantId,
    isHydrated,
    hasStoredViewSettings,
    isViewPreferenceSettled,
  ]);

  const handleRowClick = useCallback(
    (keyId: number | string) => {
      navigate(scoped(`services/language/translations/${keyId}`), {
        state: { returnSearch: globalThis.location.search },
      });
    },
    [navigate, scoped],
  );

  const onPageChangeHandler = (pageNumber: number) => {
    setRowSelection({});
    setQueryParams((prev) => ({
      ...prev,
      pageNumber,
    }));
  };

  const onPageSizeChangeHandler = (pageSize: number) => {
    setRowSelection({});
    setQueryParams((prev) => ({
      ...prev,
      pageSize: toKeyPageSize(pageSize, stableTotalCount),
      pageNumber: 0,
    }));
  };

  const areTableFiltersDisabled = !isLoading && !hasActiveFilters && currentTotalCount === 0;
  const areLanguageKeyActionsDisabled = isLoading || areTableFiltersDisabled;
  const previousTotalCountRef = useRef(currentTotalCount);
  if (!isLoading) previousTotalCountRef.current = currentTotalCount;
  const stableTotalCount = isLoading ? previousTotalCountRef.current : currentTotalCount;
  const pageSizeOptions = useMemo(() => getPageSizeOptions(stableTotalCount), [stableTotalCount]);

  const handleToggleExpanded = useCallback((itemId: string) => {
    setExpandedRowId((current) => (current === itemId ? null : itemId));
  }, []);

  const columns = useLanguageTableColumns({
    expandedRowId,
    languageListData,
    languageModules,
    isLanguageModulesPending: isLanguageModulesLoading || isSyncingModules,
    onSortChange: handleSortChange,
    onToggleExpanded: handleToggleExpanded,
    selectedLanguages,
    selectedOptionalColumns,
    sortQueryParams,
    translatingKeys,
    selectAllLabel: getSelectAllLabel(isAllView, allViewKeys.length),
    clearSelectionOnUntickAll: isAllView,
  });

  const tableData = useMemo(() => {
    if (isAllView) return allViewKeys;
    return blocksLanguageKeyData?.keys || [];
  }, [isAllView, allViewKeys, blocksLanguageKeyData]);

  const { expectedRowCount, skeletonRowCount } = getRowCountTargets(
    isAllView,
    stableTotalCount,
    queryParams.pageNumber ?? 0,
    pagedPageSize,
  );
  const isFetchingNewPage = isFetching && isPlaceholderData;
  const showLoadingSkeleton =
    isLoading || (isFetchingNewPage && tableData.length !== expectedRowCount);
  const tableViewportMinHeight =
    80 + Math.min(pagedPageSize, MAX_SKELETON_ROWS) * TABLE_ROW_HEIGHT_ESTIMATE;
  const tableViewportRef = useRef<HTMLDivElement>(null);
  const [tableViewportWidth, setTableViewportWidth] = useState(0);

  useEffect(() => {
    const element = tableViewportRef.current;
    if (!element || typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(([entry]) => {
      setTableViewportWidth(entry.contentRect.width);
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  const table = useReactTable({
    data: tableData,
    columns,
    getRowId: (row) => row.itemId,
    getCoreRowModel: getCoreRowModel(),
    state: {
      rowSelection: rowSelectionState,
    },
    onRowSelectionChange: setRowSelection,
    enableRowSelection: true,
  });

  const stretchedColumnWidths = getStretchedColumnWidths(
    table.getVisibleLeafColumns().map((column) => column.id),
    tableViewportWidth,
    globalThis.window?.innerWidth ?? 0,
  );

  const tableRows = table.getRowModel().rows;
  const queryClient = useQueryClient();
  const tableHeaderRef = useRef<HTMLTableSectionElement>(null);
  const { fetchNextPage } = allViewQuery;
  const loadNextAllViewChunk = useCallback(() => void fetchNextPage(), [fetchNextPage]);

  const resetAllView = useCallback(() => {
    void queryClient.resetQueries({ queryKey: localizationQueryKeys.languageKeys.infinitePrefix });
    if (tableViewportRef.current) tableViewportRef.current.scrollTop = 0;
  }, [queryClient]);

  const allViewFiltersHash = JSON.stringify([
    queryParams.search,
    queryParams.moduleIds,
    queryParams.missingLanguages,
    queryParams.duplicates,
    queryParams.glossaryIssues,
    createDateRange,
    lastUpdateDateRange,
    resourceSearchFilters,
    sortQueryParams,
  ]);
  const cursorResetDoneRef = useRef(false);
  useEffect(() => {
    cursorResetDoneRef.current = false;
    if (isAllView && tableViewportRef.current) tableViewportRef.current.scrollTop = 0;
  }, [isAllView, allViewFiltersHash]);

  // A new filter or leaving the All view is a different list; select-all doesn't carry over to it.
  useEffect(() => {
    isSelectingAllLoadedRef.current = false;
  }, [isAllView, allViewFiltersHash]);

  // The All view counts selected keys that are no longer loaded, so a selection made under other
  // filters could include keys the new list hides.
  useEffect(() => {
    leaveAllMatching();
    if (!isAllView) return;
    setRowSelectionState((current) => (Object.keys(current).length > 0 ? {} : current));
  }, [isAllView, allViewFiltersHash, tenantId, leaveAllMatching]);

  useEffect(() => {
    // While all matching keys are selected, every loaded row is ticked unless it was excluded.
    if (!isAllMatchingSelected && !isSelectingAllLoadedRef.current) return;
    const loadedKeyIds = allViewKeys
      .map((key) => key.itemId)
      .filter((itemId) => !excludedKeyIds.has(itemId));
    setRowSelectionState((current) => withRowsSelected(current, loadedKeyIds));
  }, [allViewKeys, isAllMatchingSelected, excludedKeyIds]);

  const allViewErrorCode = getKeyListErrorCode(allViewQuery.error);
  useEffect(() => {
    if (!isAllView || !allViewErrorCode || !CURSOR_RESET_ERROR_CODES.has(allViewErrorCode)) return;
    if (cursorResetDoneRef.current) return;
    cursorResetDoneRef.current = true;
    resetAllView();
  }, [isAllView, allViewErrorCode, resetAllView]);

  useEffect(() => {
    const rawPageSize = new URLSearchParams(globalThis.location?.search ?? "").get("pageSize");
    if (rawPageSize !== null && rawPageSize !== String(queryParams.pageSize)) {
      void setQueryParams((prev) => ({ ...prev, pageSize: prev.pageSize }));
    }
  }, [queryParams.pageSize, setQueryParams]);

  const loadedSelectedRows = table.getSelectedRowModel().rows.map((row) => row.original);
  // The All view drops its oldest chunks while scrolling; their selected keys still count.
  const selectedKeys = isAllView
    ? getSelectedRowIds(rowSelectionState)
    : loadedSelectedRows.map((row) => row.itemId);
  const allMatchingCount = allViewTotalCount - excludedKeyIds.size;
  const selectedCount = isAllMatchingSelected ? allMatchingCount : selectedKeys.length;
  // Offered once every loaded row is selected and more keys match; not when the total is unknown
  // or the duplicates list was cut short, since the server then can't resolve the same set.
  const canEscalateToAllMatching =
    isAllView &&
    !isAllMatchingSelected &&
    !showDuplicatesTruncatedNote &&
    allViewTotalCount > selectedKeys.length &&
    areAllRowsSelected(
      allViewKeys.map((key) => key.itemId),
      rowSelectionState,
    );
  const isAllMatchingOverLimit = allViewTotalCount > MAX_BULK_KEY_SELECTION;
  const isBulkActionPending = isBulkDeletingKeys || isBulkTranslatingKeys;
  const bulkEditDisabledReason = getBulkEditDisabledReason(
    isAllMatchingSelected,
    selectedKeys.length > loadedSelectedRows.length,
    t,
  );
  const bulkActionLimitReason =
    selectedCount > MAX_BULK_KEY_SELECTION
      ? t("LANGUAGE_TABLE.BULK_SELECTION_LIMIT", {
          formatted: MAX_BULK_KEY_SELECTION.toLocaleString(),
        })
      : undefined;
  const overLimitText = t("LANGUAGE_TABLE.ALL_MATCHING_OVER_LIMIT", {
    formatted: MAX_BULK_KEY_SELECTION.toLocaleString(),
  });

  const selectAllMatching = () => {
    setExcludedKeyIds(new Set());
    setIsAllMatchingSelected(true);
  };

  /** The toast for a refused "all matching" action; a changed key set also reloads the list. */
  const describeAllMatchingError = (fallback: (error: unknown) => string) => (error: unknown) => {
    const targetError = getBulkKeyTargetError(error);
    if (targetError?.code === BULK_KEY_SET_CHANGED) {
      return t("LANGUAGE_TABLE.ALL_MATCHING_CHANGED", {
        formatted: (targetError.matchedCount ?? 0).toLocaleString(),
      });
    }
    if (targetError?.code === BULK_TOO_MANY_KEYS) return overLimitText;
    if (targetError?.code === KEY_LIST_QUERY_TIMEOUT) return t("LANGUAGE_TABLE.ALL_MATCHING_TIMEOUT");
    return fallback(error);
  };

  const onAllMatchingException = (error: unknown) => {
    if (getBulkKeyTargetError(error)?.code !== BULK_KEY_SET_CHANGED) return;
    leaveAllMatching();
    resetAllView();
  };

  const bulkDeleteModalData = {
    dialogTitle: t("LANGUAGE_TABLE.BULK_DELETE_TITLE"),
    dialogSubtitle: isAllMatchingSelected
      ? t("LANGUAGE_TABLE.BULK_DELETE_MATCHING_SUBTITLE", {
          count: selectedCount,
          formatted: selectedCount.toLocaleString(),
        })
      : t("LANGUAGE_TABLE.BULK_DELETE_SUBTITLE", { count: selectedCount }),
    confirmButton: t(COMMON_DELETE),
    cancelButton: t(COMMON_CANCEL),
  };

  const bulkTranslateModalData = {
    dialogTitle: t("LANGUAGE_TABLE.BULK_TRANSLATE_TITLE"),
    dialogSubtitle: isAllMatchingSelected
      ? t("LANGUAGE_TABLE.BULK_TRANSLATE_MATCHING_SUBTITLE", {
          count: selectedCount,
          formatted: selectedCount.toLocaleString(),
        })
      : t("LANGUAGE_TABLE.BULK_TRANSLATE_SUBTITLE", { count: selectedCount }),
    confirmButton: t(LANGUAGE_TABLE_TRANSLATE),
    cancelButton: t(COMMON_CANCEL),
  };

  const onConfirmBulkDelete = async () => {
    if (!tenantId || selectedCount <= 0 || bulkActionLimitReason) return;

    const wasAllMatching = isAllMatchingSelected;
    await runKeyAction({
      request: () =>
        bulkDeleteAsync(
          wasAllMatching
            ? {
                filter: allViewFilter,
                excludedItemIds: [...excludedKeyIds],
                expectedCount: allMatchingCount,
              }
            : { itemIds: selectedKeys },
        ),
      success: {
        title: t(COMMON_SUCCESS),
        description: t("LANGUAGE_TABLE.KEYS_DELETED_SUCCESSFULLY"),
      },
      onSuccess: () => {
        setIsBulkDeleteDialogOpen(false);
        setRowSelection({});
        if (wasAllMatching) resetAllView();
      },
      describeErrors: getDeleteKeysErrorMessage,
      describeException: wasAllMatching
        ? describeAllMatchingError(getDeleteKeysErrorMessage)
        : getDeleteKeysErrorMessage,
      onException: (error) => {
        if (!wasAllMatching) return;
        setIsBulkDeleteDialogOpen(false);
        onAllMatchingException(error);
      },
    });
  };

  const clearTranslatingKeys = (keyIds: Set<string>) => {
    setTranslatingKeys((prev) => removeKeysFromSet(prev, keyIds));
  };

  const onConfirmBulkTranslate = async () => {
    if (!tenantId || selectedCount <= 0 || bulkActionLimitReason) return;

    const wasAllMatching = isAllMatchingSelected;
    const options = {
      ProjectKey: tenantId,
      messageCoRelationId: shortGuidGenerator(8),
      defaultLanguage: defaultLanguageCode,
    };
    const payload = wasAllMatching
      ? {
          ...options,
          filter: allViewFilter,
          excludedKeyIds: [...excludedKeyIds],
          expectedCount: allMatchingCount,
        }
      : { ...options, keyIds: selectedKeys };

    await runKeyAction({
      request: () => bulkTranslateAsync(payload),
      success: {
        title: t("LANGUAGE_TABLE.PROCESSING_TRANSLATION"),
        description: t("LANGUAGE_TABLE.BULK_TRANSLATION_IN_PROGRESS"),
      },
      onSuccess: () => {
        const keysToTranslate = new Set(selectedKeys);
        setTranslatingKeys((prev) => addKeysToSet(prev, selectedKeys));
        setIsBulkTranslateDialogOpen(false);
        setRowSelection({});
        if (wasAllMatching) resetAllView();

        setTimeout(() => clearTranslatingKeys(keysToTranslate), 60000);
      },
      describeErrors: stringifyError,
      describeException: wasAllMatching ? describeAllMatchingError(stringifyError) : stringifyError,
      onException: (error) => {
        if (!wasAllMatching) return;
        setIsBulkTranslateDialogOpen(false);
        onAllMatchingException(error);
      },
    });
  };

  const handleExportClick = () => {
    setIsExportDialogOpen(true);
  };

  const handleImportClick = () => {
    setIsImportDialogOpen(true);
  };

  const toggleLanguage = (language: string) => {
    toggleLanguageInStore(language);
  };

  const handleAutoTranslateClick = () => {
    setIsAutoTranslateDialogOpen(true);
  };

  useEffect(() => {
    if (tabId === "history") {
      setQueryParams(null);
      sortReset();
    }
  }, [tabId, setQueryParams, sortReset]);

  const selectAll = () => {
    setSelectedLanguages(
      selectedLanguages.length === languageListData?.length
        ? languageListData.filter((lang) => lang.isDefault).map((lang) => lang.languageCode)
        : languageListData?.map((lang) => lang.languageCode) || [],
    );
  };

  async function generateUilmFiles() {
    await runKeyAction({
      request: () => mutateAsync({ guid: uuidv4() }),
      success: {
        title: t(COMMON_SUCCESS),
        description: t("LANGUAGE_TABLE.FILE_GENERATION_IN_PROGRESS"),
      },
      onSuccess: () => setIsPublishChangesDialogOpen(false),
      describeErrors: stringifyError,
      describeException: stringifyError,
    });
  }

  // Placeholder rows with stable keys, so a loading table doesn't remount them every render.
  const renderSkeletonRows = () =>
    SKELETON_ROW_IDS.slice(0, skeletonRowCount).map((skeletonRowId) => (
      <TableRow key={skeletonRowId} className="group h-9 border-border md:h-11">
        {table.getVisibleLeafColumns().map((column) => (
          <TableCell key={column.id} className={getStickyBodyCellClassName(column.id)}>
            <Skeleton className={getTableSkeletonClassName(column.id)} />
          </TableCell>
        ))}
        <TableCell aria-hidden="true" className="p-0" />
      </TableRow>
    ));

  const tableColSpan = table.getVisibleLeafColumns().length + 1;
  // The default language is the source text; its column gets the faint source tint.
  const sourceColumnId = `resources_${defaultLanguageCode}`;
  const languageCount = languageListData?.length ?? 0;
  const pageSummary = [
    t("LANGUAGE_TABLE.KEYS_COUNT", {
      count: stableTotalCount,
      formatted: stableTotalCount.toLocaleString(),
    }),
    t("LANGUAGE_TABLE.LANGUAGES_COUNT", {
      count: languageCount,
      formatted: languageCount.toLocaleString(),
    }),
  ].join(" · ");
  // Column header row(s) plus the per-column search row.
  const headerRowCount = table.getHeaderGroups().length + 1;
  const layout = getKeyTableLayout({
    isAllView,
    minHeight: tableViewportMinHeight,
    allViewRowCount: allViewTotalCount + headerRowCount,
    pageNumber: queryParams.pageNumber,
    pagedPageSize,
    totalCount: stableTotalCount,
  });

  // A key's row plus its inline details when expanded; shared by the paged table and the All view.
  const renderKeyRow = (row: Row<IBlocksLanguageKey>, ariaRowIndex?: number) => {
    const isRowExpanded = expandedRowId === row.original.itemId;
    return (
      <>
        <TableRow
          isHoverable
          tabIndex={0}
          className="group border-border text-[13px] font-normal text-medium-emphasis hover:bg-primary/[0.04] focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring"
          data-state={row.getIsSelected() && "selected"}
          aria-rowindex={ariaRowIndex}
          onClick={() => handleRowClick(row.original.itemId)}
          onKeyDown={(event) => {
            // Only the row itself opens the key; keys pressed in its checkbox or buttons stay theirs.
            if (event.target !== event.currentTarget) return;
            if (event.key !== "Enter" && event.key !== " ") return;
            event.preventDefault();
            handleRowClick(row.original.itemId);
          }}
        >
          {row.getVisibleCells().map((cell) => (
            <TableCell
              key={cell.id}
              className={`${getStickyBodyCellClassName(cell.column.id)} ${cell.column.id === sourceColumnId ? "bg-primary/[0.03] text-high-emphasis" : ""}`}
            >
              {flexRender(cell.column.columnDef.cell, cell.getContext())}
            </TableCell>
          ))}
          <TableCell aria-hidden="true" className="p-0" />
        </TableRow>
        {isRowExpanded && (
          <TableRow className="border-border bg-surface-warm hover:bg-surface-warm">
            <TableCell colSpan={tableColSpan} className="p-0">
              <InlineKeyDetails
                key={`${row.original.itemId}-${row.original.lastUpdateDate}-${languageListData?.map((language) => language.languageCode).join(",")}`}
                keyDetails={row.original}
                languageListData={languageListData ?? []}
                languageModules={languageModules ?? []}
                onDelete={() => onDeleteClick(row.original.itemId)}
                onTranslate={() => onTranslateClick(row.original.itemId)}
              />
            </TableCell>
          </TableRow>
        )}
      </>
    );
  };

  const isKeysTab = tabId !== "history";

  return (
    <main className="flex min-w-0 flex-col">
      <Tabs value={tabId} className="flex w-full min-w-0 flex-col">
        <header className="flex flex-col gap-4 sm:flex-row sm:flex-wrap sm:items-end sm:justify-between">
          <div className="min-w-0">
            <h1 className="text-2xl font-semibold leading-tight tracking-[-0.03em] text-high-emphasis sm:text-[28px]">
              {isKeysTab
                ? t("LANGUAGE_TABLE.TAB_TRANSLATION_KEYS")
                : t("LANGUAGE_TABLE.TAB_HISTORY")}
            </h1>
            <div className="mt-1 min-h-5 text-[13px] text-muted-foreground">
              {!isKeysTab && t("LANGUAGE_TABLE.HISTORY_DESCRIPTION")}
              {isKeysTab &&
                (isLoading ? (
                  <Skeleton className="h-4 w-44 rounded-lg" />
                ) : (
                  <p className="tabular-nums">{pageSummary}</p>
                ))}
            </div>
          </div>
          {isKeysTab && (
            <div className="grid w-full grid-cols-[auto_1fr_1fr] gap-2 sm:flex sm:w-auto sm:items-center">
              <DropdownMenu modal={false}>
                <DropdownMenuTrigger asChild>
                  <Button
                    onClick={(e) => e.stopPropagation()}
                    variant="outline"
                    className={`${HEADER_BUTTON_CLASS} w-9 px-0`}
                    aria-label={t("LANGUAGE_TABLE.MORE_ACTIONS")}
                    title={t("LANGUAGE_TABLE.MORE_ACTIONS")}
                  >
                    <EllipsisVertical className="h-4 w-4" aria-hidden="true" />
                  </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" className="min-w-48 rounded-lg">
                  <DropdownMenuItem
                    className="cursor-pointer"
                    onSelect={(e) => {
                      e.preventDefault();
                      handleImportClick();
                    }}
                  >
                    <FolderInput className="mr-2 h-4 w-4" aria-hidden="true" />
                    <span>{t("LANGUAGE_TABLE.IMPORT_KEYS")}</span>
                  </DropdownMenuItem>
                  <DropdownMenuItem
                    className="cursor-pointer"
                    onSelect={(e) => {
                      e.preventDefault();
                      handleExportClick();
                    }}
                  >
                    <FolderOutput className="mr-2 h-4 w-4" aria-hidden="true" />
                    <span>{t("LANGUAGE_TABLE.EXPORT_KEYS")}</span>
                  </DropdownMenuItem>
                  <DropdownMenuItem
                    className="cursor-pointer"
                    onSelect={() => navigate(scoped("services/language/export-history"))}
                  >
                    <History className="mr-2 h-4 w-4" aria-hidden="true" />
                    <span>{t("LANGUAGE_TABLE.EXPORT_HISTORY")}</span>
                  </DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenu>
              <Dialog open={isImportDialogOpen} onOpenChange={setIsImportDialogOpen}>
                {isImportDialogOpen && (
                  <ImportFileModal
                    dialogTitle={t("LANGUAGE_TABLE.IMPORT_KEYS_TITLE")}
                    data={[]}
                    projectKey={tenantId}
                    onClose={() => setIsImportDialogOpen(false)}
                    onImportStarted={onImportStarted}
                    onImportRequestFailed={onImportRequestFailed}
                  />
                )}
              </Dialog>
              <Dialog open={isExportDialogOpen} onOpenChange={setIsExportDialogOpen}>
                <ExportKey open={isExportDialogOpen} onClose={() => setIsExportDialogOpen(false)} />
              </Dialog>
              <Button
                onClick={onPublishChangesClick}
                variant="outline"
                className={HEADER_BUTTON_CLASS}
                disabled={areLanguageKeyActionsDisabled}
              >
                <Rocket className="h-4 w-4" aria-hidden="true" />
                <span>{t("LANGUAGE_TABLE.PUBLISH_CHANGES")}</span>
              </Button>
              <Button
                variant="default"
                className={`${HEADER_BUTTON_CLASS} border-0 bg-primary text-primary-foreground hover:bg-primary-hover`}
                onClick={() => navigate(scoped("services/language/translations/new-key"))}
              >
                <Plus className="h-4 w-4" aria-hidden="true" />
                <span>{t("LANGUAGE_TABLE.NEW_KEY")}</span>
              </Button>
            </div>
          )}
        </header>
        <TabsList className={`${underlineTabsListClass} mt-5 border-border sm:mt-6`}>
          <TabsTrigger
            onClick={() => setTabId("keys")}
            value="keys"
            className={PAGE_TAB_TRIGGER_CLASS}
          >
            {t("LANGUAGE_TABLE.TAB_TRANSLATION_KEYS")}
          </TabsTrigger>
          <TabsTrigger
            onClick={() => setTabId("history")}
            value="history"
            className={PAGE_TAB_TRIGGER_CLASS}
          >
            {t("LANGUAGE_TABLE.TAB_HISTORY")}
          </TabsTrigger>
        </TabsList>
        <TabsContent value="keys" className="mt-5 sm:mt-6">
          <section
            aria-labelledby={translationsHeadingId}
            className="frost-card flex min-w-0 flex-col"
          >
            <div className="flex min-h-[54px] flex-wrap items-center justify-between gap-x-3 gap-y-2 px-3 py-2 sm:px-4">
              <div className="flex min-w-0 flex-wrap items-center gap-2">
                <h2
                  id={translationsHeadingId}
                  className="text-[15px] font-semibold tracking-[-0.01em] text-high-emphasis"
                >
                  {t("LANGUAGE_TABLE.TRANSLATIONS")}
                </h2>
                <DuplicateKeysChips />
              </div>
              <div className="flex items-center gap-2">
                <Button
                  variant="outline"
                  className={HEADER_BUTTON_CLASS}
                  onClick={handleAutoTranslateClick}
                  disabled={areLanguageKeyActionsDisabled}
                >
                  <Wand className="h-4 w-4 text-primary" aria-hidden="true" />
                  <span className="sr-only lg:not-sr-only">
                    {t("LANGUAGE_TABLE.AUTO_TRANSLATE_ALL")}
                  </span>
                </Button>
                <DropdownMenu>
                  <DropdownMenuTrigger asChild>
                    <Button variant="outline" className={HEADER_BUTTON_CLASS}>
                      <Settings2 className="h-4 w-4" aria-hidden="true" />
                      <span className="sr-only lg:not-sr-only">{t("common:VIEW")}</span>
                    </Button>
                  </DropdownMenuTrigger>
                  <DropdownMenuContent align="end" className="min-w-52 rounded-lg">
                    <DropdownMenuLabel>
                      <div className="flex items-center space-x-2">
                        <Checkbox
                          id="terms"
                          checked={selectedLanguages.length === languageListData?.length}
                          onCheckedChange={selectAll}
                        />
                        <label htmlFor="terms">{t("LANGUAGE_TABLE.LANGUAGES")}</label>
                      </div>
                    </DropdownMenuLabel>
                    <DropdownMenuSeparator />
                    {languageListData?.map((language) => (
                      <DropdownMenuCheckboxItem
                        key={language.languageCode}
                        checked={selectedLanguages.includes(language.languageCode)}
                        onCheckedChange={() => toggleLanguage(language.languageCode)}
                      >
                        {language.languageName}
                      </DropdownMenuCheckboxItem>
                    ))}
                    <DropdownMenuSeparator />
                    <DropdownMenuCheckboxItem
                      checked={selectedOptionalColumns.includes("completeness")}
                      onCheckedChange={() => toggleOptionalColumn("completeness")}
                    >
                      {t("LANGUAGE_TABLE.COMPLETENESS")}
                    </DropdownMenuCheckboxItem>
                    <DropdownMenuCheckboxItem
                      checked={selectedOptionalColumns.includes("createDate")}
                      onCheckedChange={() => toggleOptionalColumn("createDate")}
                    >
                      {t("LANGUAGE_TABLE.CREATED_DATE")}
                    </DropdownMenuCheckboxItem>
                    <DropdownMenuCheckboxItem
                      checked={selectedOptionalColumns.includes("lastUpdateDate")}
                      onCheckedChange={() => toggleOptionalColumn("lastUpdateDate")}
                    >
                      {t("LANGUAGE_TABLE.LAST_UPDATED_DATE")}
                    </DropdownMenuCheckboxItem>
                  </DropdownMenuContent>
                </DropdownMenu>
              </div>
            </div>
            <div className="border-t border-border px-3 py-2.5 sm:px-4">
              {isLanguageModulesLoading ? (
                <div className="flex flex-wrap items-center gap-2">
                  <Skeleton className="h-8 w-[150px] rounded-lg" />
                  <Skeleton className="h-8 w-[180px] rounded-lg" />
                  <Skeleton className="h-8 w-[140px] rounded-lg" />
                  <Skeleton className="h-8 w-[160px] rounded-lg" />
                  <Skeleton className="h-8 w-[170px] rounded-lg" />
                </div>
              ) : (
                <LanguageTableToolbar
                  languageModulesData={languageModules || []}
                  languagesData={languageListData || []}
                  glossaryIssueCount={glossaryIssueCount}
                  disabled={areTableFiltersDisabled}
                />
              )}
            </div>
            <BulkSelectionBar
              selectedCount={selectedCount}
              selectedKeysCount={selectedKeys.length}
              isAllMatchingSelected={isAllMatchingSelected}
              isAllView={isAllView}
              allViewTotalCount={allViewTotalCount}
              canEscalateToAllMatching={canEscalateToAllMatching}
              isAllMatchingOverLimit={isAllMatchingOverLimit}
              overLimitText={overLimitText}
              isBulkActionPending={isBulkActionPending}
              bulkEditDisabledReason={bulkEditDisabledReason}
              bulkActionLimitReason={bulkActionLimitReason}
              onClearSelection={() => setRowSelection({})}
              onSelectAllMatching={selectAllMatching}
              onSelectLoadedOnly={leaveAllMatching}
              onBulkEdit={() => setIsBulkEditDialogOpen(true)}
              onBulkTranslate={() => setIsBulkTranslateDialogOpen(true)}
              onBulkDelete={() => setIsBulkDeleteDialogOpen(true)}
            />
            {showDuplicatesTruncatedNote && (
              <p
                className="border-t border-border bg-sunset-soft px-3 py-2 text-[13px] text-warn-ink sm:px-4"
                data-testid="duplicates-truncated-note"
              >
                {t("LANGUAGE_TABLE.DUPLICATES_TRUNCATED")}
              </p>
            )}
            <div
              className={`${layout.viewportClassName} border-t border-border bg-card last:rounded-b-[12px]`}
              style={layout.viewportStyle}
              data-testid="language-table-viewport"
              ref={tableViewportRef}
            >
              <Table className="table-fixed text-[13px]" aria-rowcount={layout.ariaRowCount}>
                <colgroup>
                  {table.getVisibleLeafColumns().map((column) => (
                    <col
                      key={column.id}
                      className={getTableColumnClassName(column.id)}
                      style={
                        stretchedColumnWidths[column.id]
                          ? { width: `${stretchedColumnWidths[column.id]}px` }
                          : undefined
                      }
                    />
                  ))}
                  <col />
                </colgroup>
                <TableHeader
                  ref={tableHeaderRef}
                  className={`bg-surface-warm ${layout.headerClassName ?? ""}`}
                >
                  {table.getHeaderGroups().map((headerGroup) => (
                    <TableRow key={headerGroup.id} className="border-none hover:bg-transparent">
                      {headerGroup.headers.map((header) => (
                        <TableHead
                          key={header.id}
                          className={`h-0 pt-3 align-top text-xs font-medium text-muted-foreground ${getStickyHeaderClassName(header.column.id)}`}
                        >
                          {header.isPlaceholder
                            ? null
                            : flexRender(header.column.columnDef.header, header.getContext())}
                        </TableHead>
                      ))}
                      <TableHead aria-hidden="true" className="h-0 p-0" />
                    </TableRow>
                  ))}

                  <TableRow className="border-b border-border-default hover:bg-transparent">
                    {table.getAllColumns().map((column) => {
                      if (column.id === "keyName") {
                        return (
                          <TableHead key={column.id} className="py-1.5">
                            <div className="w-[300px] md:w-[200px]">
                              <FilterControls.SearchInput
                                value={keySearch}
                                onChange={updateKeySearch}
                                placeholder={t("LANGUAGE_TABLE.SEARCH_PLACEHOLDER")}
                                className={COLUMN_SEARCH_CLASS}
                                disabled={areTableFiltersDisabled}
                              />
                            </div>
                          </TableHead>
                        );
                      }

                      if (column.id.includes("resources_")) {
                        const lang = column.id.replace("resources_", "");
                        return (
                          <TableHead key={column.id} className="py-1.5">
                            <div className="w-[300px] md:w-[200px]">
                              <FilterControls.SearchInput
                                value={resourceSearchMap[lang] ?? ""}
                                onChange={(value) => updateResourceSearch(lang, value)}
                                placeholder={t("LANGUAGE_TABLE.SEARCH_PLACEHOLDER")}
                                className={COLUMN_SEARCH_CLASS}
                                disabled={areTableFiltersDisabled}
                              />
                            </div>
                          </TableHead>
                        );
                      }
                      return (
                        <TableHead
                          key={column.id}
                          className={getStickyHeaderClassName(column.id)}
                        />
                      );
                    })}
                    <TableHead aria-hidden="true" className="p-0" />
                  </TableRow>
                </TableHeader>
                <LanguageTableRows
                  isAllView={isAllView}
                  showLoadingSkeleton={showLoadingSkeleton}
                  rows={tableRows}
                  renderSkeletonRows={renderSkeletonRows}
                  renderKeyRow={renderKeyRow}
                  scrollElementRef={tableViewportRef}
                  headerRef={tableHeaderRef}
                  headerRowCount={headerRowCount}
                  colSpan={tableColSpan}
                  headCursor={allViewQuery.data?.pageParams[0]}
                  hasNextPage={allViewQuery.hasNextPage}
                  isFetchingNextPage={allViewQuery.isFetchingNextPage}
                  isFetchNextPageError={allViewQuery.isFetchNextPageError}
                  isAllViewError={allViewQuery.isError}
                  onLoadMore={loadNextAllViewChunk}
                  onBackToTop={resetAllView}
                  onRefetchAllView={() => void allViewQuery.refetch()}
                  hasActiveFilters={hasActiveFilters}
                  isGlossaryIssuesFilterOn={queryParams.glossaryIssues}
                  importProgress={importProgress}
                />
              </Table>
            </div>
            {stableTotalCount > 0 && (
              <div
                data-testid="language-table-footer"
                className={`flex min-h-12 items-center border-t border-border px-3 py-2 text-xs text-muted-foreground tabular-nums sm:px-4 md:justify-end ${showLoadingSkeleton ? "invisible pointer-events-none" : ""}`}
                aria-hidden={showLoadingSkeleton || undefined}
              >
                <Pagination
                  page={layout.paginationPage}
                  pageSize={layout.paginationPageSize}
                  totalCount={stableTotalCount}
                  pageSizeOptions={pageSizeOptions}
                  onChange={onPageChangeHandler}
                  onPageSizeChange={onPageSizeChangeHandler}
                  mode={layout.paginationMode}
                  loadedCount={tableData.length}
                />
              </div>
            )}
          </section>
          <Dialog open={isAutoTranslateDialogOpen} onOpenChange={setIsAutoTranslateDialogOpen}>
            <AutoTranslate onClose={() => setIsAutoTranslateDialogOpen(false)} />
          </Dialog>
        </TabsContent>
        <TabsContent value="history" className="mt-5 sm:mt-6">
          <LocalizationTimeline />
        </TabsContent>
        <Dialog open={isDeleteDialogOpen} onOpenChange={setIsDeleteDialogOpen}>
          <ConfirmationModal
            onCancel={() => {}}
            onConfirm={onConfirmDelete}
            data={deleteLanguageKeyModalData}
            buttonState={{ confirm: { disable: isDeleteLanguageKeyPending } }}
          />
        </Dialog>
        <Dialog open={isPublishChangesDialogOpen} onOpenChange={setIsPublishChangesDialogOpen}>
          <ConfirmationModal
            onCancel={() => {}}
            onConfirm={generateUilmFiles}
            data={publishChangesModalData}
            buttonState={{ confirm: { disable: isPending } }}
          />
        </Dialog>
        <Dialog open={isTranslateDialogOpen} onOpenChange={setIsTranslateDialogOpen}>
          <ConfirmationModal
            onCancel={() => {}}
            onConfirm={onConfirmTranslate}
            data={translateKeyModalData}
            buttonState={{ confirm: { disable: isTranslatingKey } }}
          />
        </Dialog>
        <Dialog open={isBulkDeleteDialogOpen} onOpenChange={setIsBulkDeleteDialogOpen}>
          <ConfirmationModal
            onCancel={() => {}}
            onConfirm={onConfirmBulkDelete}
            data={bulkDeleteModalData}
            buttonState={{ confirm: { disable: isBulkDeletingKeys } }}
          />
        </Dialog>
        <Dialog open={isBulkTranslateDialogOpen} onOpenChange={setIsBulkTranslateDialogOpen}>
          <ConfirmationModal
            onCancel={() => {}}
            onConfirm={onConfirmBulkTranslate}
            data={bulkTranslateModalData}
            buttonState={{ confirm: { disable: isBulkTranslatingKeys } }}
          />
        </Dialog>
        <Dialog open={isBulkEditDialogOpen} onOpenChange={setIsBulkEditDialogOpen}>
          {isBulkEditDialogOpen && (
            <BulkEditKeysDialog
              keys={loadedSelectedRows}
              languages={languageListData ?? []}
              onCancel={() => setIsBulkEditDialogOpen(false)}
              onSaved={() => {
                setIsBulkEditDialogOpen(false);
                setRowSelection({});
              }}
            />
          )}
        </Dialog>
      </Tabs>
    </main>
  );
}
