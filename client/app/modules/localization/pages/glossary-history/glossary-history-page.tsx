import { useMemo, useState } from "react";
import { Link, useNavigate } from "react-router";
import { ChevronDown, LoaderCircle, X } from "lucide-react";
import { useScopedPath } from "@seliseblocks/genesis-os";
import { type TFunction, useT } from "@seliseblocks/genesis-os/i18n";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import GlossaryHistoryChangesDialog from "@/modules/localization/components/glossary/glossary-history-changes-dialog";
import {
  GlossaryHistoryChangeSummary,
  GlossaryHistoryDate,
  GlossaryHistoryStatusChange,
} from "@/modules/localization/components/glossary/glossary-history-list";
import { LocalizationBreadcrumb } from "@/modules/localization/components/shared/localization-breadcrumb/localization-breadcrumb";
import { Pagination } from "@/modules/localization/components/shared/pagination/pagination";
import useIsMobile from "@/modules/localization/hooks/use-is-mobile";
import {
  useGetGlossaryHistory,
  useGetLanguageModules,
  useGetLanguages,
  useResolveGlossariesByIds,
} from "@/modules/localization/hooks/use-language-manager";
import {
  GLOSSARY_HISTORY_ACTIONS,
  GLOSSARY_HISTORY_PAGE_SIZES,
  type GlossaryHistoryAction,
  type GlossaryHistoryPageSize,
  type IGlossaryHistoryEntry,
} from "@/modules/localization/models/glossary-history";
import {
  ACTION_LABEL_KEYS,
  getActionLabel,
  getSourceLabel,
  type GlossaryHistoryLookups,
} from "@/modules/localization/utils/glossary-history";

const LOCALIZATION_GLOSSARY_MODULE = "localization.glossary";

const SKELETON_ROW_KEYS = [
  "project-history-row-0",
  "project-history-row-1",
  "project-history-row-2",
];

/** Labels of the action filter, without a module name ("Added to module"). */
const filterLabel = (t: TFunction, action: GlossaryHistoryAction) =>
  t(ACTION_LABEL_KEYS[action], { module: "" }).trim();

interface TermCellProps {
  entry: IGlossaryHistoryEntry;
  exists: boolean;
  isDeleted: boolean;
}

/** The term as a link to its page when it exists, else its name and a "Deleted" badge (H11, H12). */
const TermCell = ({ entry, exists, isDeleted }: Readonly<TermCellProps>) => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  const scoped = useScopedPath();
  if (exists) {
    return (
      <Link
        to={scoped(`services/glossary/${entry.glossaryId}`)}
        className="break-words font-medium text-primary hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      >
        {entry.glossaryName}
      </Link>
    );
  }
  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <span className="break-words font-medium text-high-emphasis">{entry.glossaryName}</span>
      {isDeleted && (
        <Badge variant="secondary" className="w-fit">
          {t("GLOSSARY_HISTORY_PAGE.DELETED")}
        </Badge>
      )}
    </span>
  );
};

/**
 * Glossary history of the whole project (SPEC41 H10–H14): every recorded change, deleted terms and imports included,
 * filtered by action. Read only: restore is offered on the term page (B2).
 */
export const GlossaryHistoryPage = () => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const isMobile = useIsMobile();
  const [actions, setActions] = useState<GlossaryHistoryAction[]>([]);
  const [pageNumber, setPageNumber] = useState(0);
  const [pageSize, setPageSize] = useState<GlossaryHistoryPageSize>(GLOSSARY_HISTORY_PAGE_SIZES[0]);
  const [viewedEntry, setViewedEntry] = useState<IGlossaryHistoryEntry | null>(null);

  const { data, isLoading, isError, isFetching, refetch } = useGetGlossaryHistory({
    pageNumber,
    pageSize,
    ...(actions.length > 0 && { actions }),
  });
  const { data: languages } = useGetLanguages();
  const { data: modules } = useGetLanguageModules();
  const lookups: GlossaryHistoryLookups = { languages, modules };

  const entries = useMemo(() => data?.items ?? [], [data]);
  const totalCount = data?.totalCount ?? 0;

  // One `GetByIds` for the page's terms (at most 50 ids), never the whole glossary (C11).
  const glossaryIds = useMemo(
    () => [...new Set(entries.map((entry) => entry.glossaryId).filter(Boolean))],
    [entries],
  );
  const { glossaries, failedIds } = useResolveGlossariesByIds(glossaryIds, glossaryIds.length > 0);
  const existingIds = new Set(glossaries.map((glossary) => glossary.itemId));
  const missingIds = new Set(failedIds);

  const termState = (entry: IGlossaryHistoryEntry) => {
    const exists = existingIds.has(entry.glossaryId);
    return { exists, isDeleted: !exists && missingIds.has(entry.glossaryId) };
  };

  const toggleAction = (action: GlossaryHistoryAction, checked: boolean) => {
    setActions((current) =>
      checked ? [...current, action] : current.filter((value) => value !== action),
    );
    setPageNumber(0);
  };

  const actionFilterText = () => {
    if (actions.length === 0) return t("GLOSSARY_HISTORY_PAGE.ALL_ACTIONS");
    if (actions.length === 1) return filterLabel(t, actions[0]);
    return t("GLOSSARY_HISTORY_PAGE.ACTIONS_SELECTED", { count: actions.length });
  };

  const openTerm = (entry: IGlossaryHistoryEntry) =>
    navigate(scoped(`services/glossary/${entry.glossaryId}`));

  const viewChangesButton = (entry: IGlossaryHistoryEntry, className?: string) => (
    <Button
      type="button"
      variant="ghost"
      size="sm"
      className={className}
      onClick={(event) => {
        event.stopPropagation();
        setViewedEntry(entry);
      }}
    >
      {t("GLOSSARY_HISTORY.VIEW_CHANGES")}
    </Button>
  );

  const renderMobileList = () => (
    <ul className="flex flex-col gap-3" aria-label={t("GLOSSARY_HISTORY_PAGE.LIST_ARIA")}>
      {entries.map((entry) => {
        const { exists, isDeleted } = termState(entry);
        return (
          <li key={entry.itemId}>
            <Card className="rounded-sm shadow-none">
              <CardContent className="grid gap-2 p-4">
                <TermCell entry={entry} exists={exists} isDeleted={isDeleted} />
                <div className="flex flex-wrap items-center gap-2">
                  <span className="text-sm text-high-emphasis">
                    {getActionLabel(t, entry, lookups)}
                  </span>
                  <GlossaryHistoryStatusChange entry={entry} />
                </div>
                <GlossaryHistoryChangeSummary entry={entry} lookups={lookups} />
                <div className="flex flex-wrap items-baseline gap-x-2">
                  <span className="text-sm font-medium text-high-emphasis">{entry.userName}</span>
                  <GlossaryHistoryDate value={entry.createDate} />
                  <span className="text-sm text-medium-emphasis">
                    {getSourceLabel(t, entry.source)}
                  </span>
                </div>
                {viewChangesButton(entry, "w-full")}
              </CardContent>
            </Card>
          </li>
        );
      })}
    </ul>
  );

  const renderTable = () => (
    <div className="w-full overflow-x-auto">
      <Table className="text-sm" aria-label={t("GLOSSARY_HISTORY_PAGE.LIST_ARIA")}>
        <TableHeader>
          <TableRow className="hover:bg-transparent">
            <TableHead className="font-bold text-medium-emphasis">
              {t("GLOSSARY_HISTORY_PAGE.COLUMN_DATE")}
            </TableHead>
            <TableHead className="font-bold text-medium-emphasis">
              {t("GLOSSARY_HISTORY_PAGE.COLUMN_TERM")}
            </TableHead>
            <TableHead className="font-bold text-medium-emphasis">
              {t("GLOSSARY_HISTORY_PAGE.COLUMN_ACTION")}
            </TableHead>
            <TableHead className="font-bold text-medium-emphasis">
              {t("GLOSSARY_HISTORY_PAGE.COLUMN_CHANGED_FIELDS")}
            </TableHead>
            <TableHead className="font-bold text-medium-emphasis">
              {t("GLOSSARY_HISTORY_PAGE.COLUMN_BY")}
            </TableHead>
            <TableHead className="font-bold text-medium-emphasis">
              {t("GLOSSARY_HISTORY_PAGE.COLUMN_SOURCE")}
            </TableHead>
            <TableHead className="font-bold text-medium-emphasis">
              <span className="sr-only">{t("GLOSSARY_HISTORY_PAGE.COLUMN_CHANGES")}</span>
            </TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {entries.map((entry) => {
            const { exists, isDeleted } = termState(entry);
            return (
              <TableRow
                key={entry.itemId}
                tabIndex={0}
                className="font-normal text-medium-emphasis focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring"
                onKeyDown={(event) => {
                  if (event.target !== event.currentTarget || event.key !== "Enter" || !exists)
                    return;
                  event.preventDefault();
                  openTerm(entry);
                }}
              >
                <TableCell className="whitespace-nowrap">
                  <GlossaryHistoryDate value={entry.createDate} />
                </TableCell>
                <TableCell>
                  <TermCell entry={entry} exists={exists} isDeleted={isDeleted} />
                </TableCell>
                <TableCell>
                  <div className="flex flex-col gap-1">
                    <span className="text-high-emphasis">{getActionLabel(t, entry, lookups)}</span>
                    <GlossaryHistoryStatusChange entry={entry} />
                  </div>
                </TableCell>
                <TableCell>
                  <GlossaryHistoryChangeSummary entry={entry} lookups={lookups} />
                </TableCell>
                <TableCell className="text-high-emphasis">{entry.userName}</TableCell>
                <TableCell>{getSourceLabel(t, entry.source)}</TableCell>
                <TableCell className="text-right">{viewChangesButton(entry)}</TableCell>
              </TableRow>
            );
          })}
        </TableBody>
      </Table>
    </div>
  );

  const renderContent = () => {
    if (isLoading) {
      return (
        <div className="flex flex-col gap-2">
          {SKELETON_ROW_KEYS.map((rowKey) => (
            <Skeleton key={rowKey} className="h-12 w-full rounded-sm" />
          ))}
        </div>
      );
    }
    if (isError || !data) {
      return (
        <div role="alert" className="flex flex-wrap items-center gap-2">
          <p className="text-sm text-medium-emphasis">{t("GLOSSARY_HISTORY.LOAD_FAILED")}</p>
          <Button
            type="button"
            size="sm"
            variant="outline"
            onClick={() => void refetch()}
            disabled={isFetching}
          >
            {isFetching && <LoaderCircle className="h-4 w-4 animate-spin" aria-hidden="true" />}
            {t("common:RETRY")}
          </Button>
        </div>
      );
    }
    if (entries.length === 0) {
      return (
        <p className="py-6 text-center text-sm text-medium-emphasis">
          {actions.length > 0 ? t("GLOSSARY_HISTORY_PAGE.NO_MATCH") : t("GLOSSARY_HISTORY.EMPTY")}
        </p>
      );
    }
    return (
      <>
        {isMobile ? renderMobileList() : renderTable()}
        <div className="mt-3 flex flex-col gap-3 border-t pt-3 md:flex-row md:items-center md:justify-between">
          <span className="text-sm text-medium-emphasis">
            {t("GLOSSARY_HISTORY_PAGE.TOTAL", { count: totalCount })}
          </span>
          <Pagination
            page={pageNumber}
            pageSize={pageSize}
            totalCount={totalCount}
            pageSizeOptions={GLOSSARY_HISTORY_PAGE_SIZES}
            onChange={setPageNumber}
            onPageSizeChange={(size) => {
              setPageSize(size === 50 ? 50 : 20);
              setPageNumber(0);
            }}
          />
        </div>
      </>
    );
  };

  return (
    <div>
      <div className="hidden md:flex">
        <LocalizationBreadcrumb />
      </div>
      <div className="mt-5 flex flex-col gap-1">
        <h1 className="text-2xl font-semibold">{t("GLOSSARY_HISTORY_PAGE.TITLE")}</h1>
        <p className="text-sm text-medium-emphasis">{t("GLOSSARY_HISTORY_PAGE.DESCRIPTION")}</p>
      </div>

      <Card className="mt-6 rounded-sm border border-border shadow-none">
        <CardHeader className="gap-2">
          <CardTitle className="text-xl text-high-emphasis">
            {t("GLOSSARY_HISTORY_PAGE.CARD_TITLE")}
          </CardTitle>
        </CardHeader>
        <div className="mb-4 flex flex-wrap items-center gap-2">
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button
                variant="outline"
                className="h-9 w-full justify-between gap-2 sm:w-[200px]"
                aria-label={`${t("GLOSSARY_HISTORY_PAGE.ACTION_FILTER")}: ${actionFilterText()}`}
              >
                <span className="truncate">{actionFilterText()}</span>
                <ChevronDown className="h-4 w-4 shrink-0" aria-hidden="true" />
              </Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="start">
              {GLOSSARY_HISTORY_ACTIONS.map((action) => (
                <DropdownMenuCheckboxItem
                  key={action}
                  checked={actions.includes(action)}
                  onCheckedChange={(checked) => toggleAction(action, checked === true)}
                  onSelect={(event) => event.preventDefault()}
                >
                  {filterLabel(t, action)}
                </DropdownMenuCheckboxItem>
              ))}
            </DropdownMenuContent>
          </DropdownMenu>
          {actions.length > 0 && (
            <Button
              type="button"
              variant="ghost"
              className="h-9 gap-1 text-medium-emphasis"
              onClick={() => {
                setActions([]);
                setPageNumber(0);
              }}
            >
              {t("common:RESET")}
              <X className="h-4 w-4" aria-hidden="true" />
            </Button>
          )}
        </div>
        <CardContent>{renderContent()}</CardContent>
      </Card>

      <GlossaryHistoryChangesDialog
        entry={viewedEntry}
        lookups={lookups}
        onClose={() => setViewedEntry(null)}
      />
    </div>
  );
};

export default GlossaryHistoryPage;
