import { useMemo, useState } from "react";
import { AlertTriangle, History, Mail, User, X } from "lucide-react";
import { parseAsArrayOf, parseAsInteger, parseAsString, useQueryStates } from "nuqs";
import { useT } from "@seliseblocks/genesis-os";
import { FilterToolbar, type FilterChangeHandler } from "@/components/filter-toolbar";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader } from "@/components/ui-kits/card/card";
import { EmptyState } from "@/components/ui-kits/empty-state/empty-state";
import { Pagination } from "@/components/ui-kits/pagination/pagination";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { useProjectAccessHistory, useProjectFeatures } from "@/hooks/use-project-access";
import { useGetPeople } from "@/hooks/use-people";
import { formatUiDate } from "@/lib/ui-locale";
import {
  ACCESS_CHANGE_KINDS,
  type IAccessHistoryEntry,
} from "@blocks-identifier/models/project-access.model";
import { I18N_MODULE, environmentName } from "../project-access/access-labels";
import { useProjectEnvironments } from "../use-project-environments";
import { describeEntry, type DetailBlock, type EntryView } from "./access-history-model";

const MIN_SEARCH = 3;
const DEFAULT_PAGE_SIZE = 10;
const DATE_FORMAT = { intl: { day: "numeric", month: "short", year: "numeric" } } as const;
const TIME_FORMAT = { intl: { hour: "2-digit", minute: "2-digit" } } as const;

type SearchField = "name" | "email";

const KIND_KEYS: Record<string, string> = {
  AccessChanged: "ACCESS_HISTORY.CHANGE_ACCESS_CHANGED",
  Invited: "ACCESS_HISTORY.CHANGE_INVITED",
  Joined: "ACCESS_HISTORY.CHANGE_JOINED",
  Removed: "ACCESS_HISTORY.CHANGE_REMOVED",
  OwnershipTransferred: "ACCESS_HISTORY.CHANGE_OWNERSHIP_TRANSFERRED",
};

/** The tab's filters, kept in the address so reload and back keep them (H7). */
export const useAccessHistoryQueryParams = () => {
  const [queryParams, setQueryParams] = useQueryStates({
    person: parseAsString.withDefault(""),
    historyPage: parseAsInteger.withDefault(0),
    historyPageSize: parseAsInteger.withDefault(DEFAULT_PAGE_SIZE),
    historySearch: parseAsString.withDefault(""),
    historySearchField: parseAsString.withDefault("name"),
    historyEnvironments: parseAsArrayOf(parseAsString).withDefault([]),
    historyChanges: parseAsArrayOf(parseAsString).withDefault([]),
  });
  return { queryParams, setQueryParams };
};

const CLEARED = {
  person: null,
  historyPage: null,
  historyPageSize: null,
  historySearch: null,
  historySearchField: null,
  historyEnvironments: null,
  historyChanges: null,
};

/** "Added:" / "Removed:" lists and the warnings of one detail block. */
const Detail = ({ block }: { block: DetailBlock }) => {
  const { t } = useT(I18N_MODULE);
  if (block.kind === "full") {
    return (
      <li className="border-t py-2 first:border-t-0">
        <p className="font-medium">{block.heading}</p>
        <p>{block.text}</p>
        {block.note && (
          <p className="flex items-start gap-1.5 text-xs text-warning-700">
            <AlertTriangle className="mt-0.5 h-3 w-3 shrink-0" aria-hidden />
            {block.note}
          </p>
        )}
      </li>
    );
  }
  const { diff } = block;
  return (
    <li className="border-t py-2 first:border-t-0">
      <p className="font-medium">{diff.heading}</p>
      {diff.added.length > 0 && (
        <p>
          <span className="text-medium-emphasis">{t("ACCESS_HISTORY.ADDED")}</span>{" "}
          {diff.added.join(", ")}
        </p>
      )}
      {diff.removed.length > 0 && (
        <p>
          <span className="text-medium-emphasis">{t("ACCESS_HISTORY.REMOVED")}</span>{" "}
          {diff.removed.join(", ")}
        </p>
      )}
      {diff.warnings.map((warning) => (
        <p key={warning} className="flex items-start gap-1.5 text-xs text-warning-700">
          <AlertTriangle className="mt-0.5 h-3 w-3 shrink-0" aria-hidden />
          {warning}
        </p>
      ))}
    </li>
  );
};

/** Title, badge, line and "Show details" of one entry. */
const WhatChanged = ({
  entry,
  view,
  open,
  onToggle,
}: {
  entry: IAccessHistoryEntry;
  view: EntryView;
  open: boolean;
  onToggle: () => void;
}) => {
  const { t } = useT(I18N_MODULE);
  const detailsId = `access-history-details-${entry.itemId}`;
  return (
    <div className="flex min-w-0 flex-col gap-0.5">
      <p className="flex flex-wrap items-center gap-2">
        <span className="font-medium">{view.title}</span>
        {entry.sensitive && <Badge variant="warning">{t("ACCESS_HISTORY.SENSITIVE")}</Badge>}
      </p>
      {view.line && <p className="text-sm text-medium-emphasis">{view.line}</p>}
      {view.details.length > 0 && (
        <>
          <Button
            variant="link"
            className="h-auto min-h-11 justify-start self-start p-0 md:min-h-0"
            aria-expanded={open}
            aria-controls={detailsId}
            onClick={onToggle}
          >
            {open ? t("ACCESS_HISTORY.HIDE_DETAILS") : t("ACCESS_HISTORY.SHOW_DETAILS")}
          </Button>
          {open && (
            <ul id={detailsId} className="text-sm">
              {view.details.map((block) => (
                <Detail
                  key={block.kind === "full" ? block.heading : block.diff.heading}
                  block={block}
                />
              ))}
            </ul>
          )}
        </>
      )}
    </div>
  );
};

const PersonCell = ({ entry, view }: { entry: IAccessHistoryEntry; view: EntryView }) => {
  const { t } = useT(I18N_MODULE);
  return (
    <div className="min-w-0">
      <p className="break-words font-medium">{view.person}</p>
      {!entry.person.inProject && (
        <p className="text-xs text-medium-emphasis">{t("ACCESS_HISTORY.NO_LONGER_IN_PROJECT")}</p>
      )}
    </div>
  );
};

const EnvironmentLabels = ({ labels }: { labels: string[] }) => (
  <div className="flex flex-wrap gap-1">
    {labels.map((label) => (
      <Badge key={label} variant="outline" className="font-normal">
        {label}
      </Badge>
    ))}
  </div>
);

const When = ({ value }: { value: string }) => {
  const date = new Date(value);
  return (
    <div className="whitespace-nowrap">
      <p>{formatUiDate(date, DATE_FORMAT)}</p>
      <p className="text-xs text-medium-emphasis">{formatUiDate(date, TIME_FORMAT)}</p>
    </div>
  );
};

const LoadingRows = () => (
  <div className="flex flex-col gap-3" aria-busy="true">
    {Array.from({ length: 5 }).map((_, index) => (
      <Skeleton key={index} className="h-12 w-full" />
    ))}
  </div>
);

export interface AccessHistoryTabProps {
  projectGroupId: string;
}

/**
 * The project's access history (SPEC38 §4), for the owner only: the People page renders this tab
 * for them alone, and the API refuses everyone else.
 */
export const AccessHistoryTab = ({ projectGroupId }: AccessHistoryTabProps) => {
  const { t } = useT(I18N_MODULE);
  const { queryParams: q, setQueryParams } = useAccessHistoryQueryParams();
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());

  const search = q.person ? "" : q.historySearch.trim();
  const searchField: SearchField = q.historySearchField === "email" ? "email" : "name";
  const history = useProjectAccessHistory(
    {
      projectGroupId,
      page: q.historyPage,
      pageSize: q.historyPageSize,
      userId: q.person || undefined,
      search: search.length >= MIN_SEARCH ? search : undefined,
      searchField,
      environments: q.historyEnvironments,
      changes: q.historyChanges,
    },
    true,
  );
  const featuresQuery = useProjectFeatures(projectGroupId);
  const { environments } = useProjectEnvironments(projectGroupId);

  const entries = useMemo(() => history.data?.changes ?? [], [history.data]);
  const features = useMemo(() => featuresQuery.data?.features ?? [], [featuresQuery.data]);
  const views = useMemo(
    () => entries.map((entry) => ({ entry, view: describeEntry(entry, features) })),
    [entries, features],
  );

  // The chip names the picked person; without an entry of theirs, from their People row.
  const personFallback = useGetPeople({
    page: 0,
    pageSize: 1,
    filter: "",
    searchField: "email",
    userId: q.person,
    enabled: Boolean(q.person) && history.isSuccess && entries.length === 0,
  });
  const fallbackDetails = personFallback.data?.peoples?.[0]?.peopleDetails;
  const personLabel =
    views[0]?.view.person ||
    fallbackDetails?.firstName ||
    fallbackDetails?.email ||
    t("ACCESS_HISTORY.UNKNOWN");

  const filtered =
    Boolean(q.person) ||
    search.length >= MIN_SEARCH ||
    q.historyEnvironments.length > 0 ||
    q.historyChanges.length > 0;
  const failed = history.isError || history.data?.isSuccess === false;
  const totalCount = history.data?.totalCount ?? 0;

  const toggle = (itemId: string) =>
    setOpen((current) => {
      const next = new Set(current);
      if (next.has(itemId)) next.delete(itemId);
      else next.add(itemId);
      return next;
    });

  type Filters = {
    search: { selected: SearchField; value: string };
    environments: string[];
    changes: string[];
  };

  const onFilterChange: FilterChangeHandler<Filters> = (key, value) => {
    if (key === "search") {
      const next = value as Filters["search"];
      void setQueryParams({
        historySearch: next.value,
        historySearchField: next.selected,
        historyPage: 0,
      });
      return;
    }
    if (key === "environments") {
      void setQueryParams({ historyEnvironments: value as string[], historyPage: 0 });
      return;
    }
    void setQueryParams({ historyChanges: value as string[], historyPage: 0 });
  };

  const onReset = () => void setQueryParams(CLEARED);

  const searchFilter = {
    key: "search" as const,
    type: "DropdownSearchInput" as const,
    label: "",
    props: {
      placeholder: t("PEOPLE_FILTER_TOOLBAR.MINIMUM_3_CHARACTERS"),
      debounceMs: 2000,
      minSearchLength: MIN_SEARCH,
      keepValueOnTypeChange: true,
      options: [
        {
          label: (
            <span className="flex items-center gap-2">
              <User className="aspect-square w-4" /> {t("common:NAME")}
            </span>
          ),
          value: "name",
        },
        {
          label: (
            <span className="flex items-center gap-2">
              <Mail className="aspect-square w-4" /> {t("common:EMAIL")}
            </span>
          ),
          value: "email",
        },
      ],
    },
  };

  const toolbar = (
    <div className="flex flex-col gap-3">
      {q.person && (
        <div className="flex">
          <span className="inline-flex max-w-full items-center gap-1 rounded-full border bg-surface py-1 pl-3 pr-1 text-sm">
            <span className="min-w-0 break-words">
              {t("ACCESS_HISTORY.PERSON_CHIP", { person: personLabel })}
            </span>
            <Button
              variant="ghost"
              className="h-8 w-8 shrink-0 rounded-full p-0"
              aria-label={t("ACCESS_HISTORY.SHOW_EVERYONE")}
              onClick={() => void setQueryParams({ person: null, historyPage: 0 })}
            >
              <X className="h-4 w-4" aria-hidden />
            </Button>
          </span>
        </div>
      )}
      <FilterToolbar<Filters>
        filters={[
          ...(q.person ? [] : [searchFilter]),
          {
            key: "environments",
            type: "MultiSelect",
            label: t("ACCESS_HISTORY.FILTER_ENVIRONMENT"),
            props: {
              options: environments.map((environment) => ({
                label: environmentName(environment.environment),
                value: environment.tenantId,
              })),
            },
          },
          {
            key: "changes",
            type: "MultiSelect",
            label: t("ACCESS_HISTORY.FILTER_CHANGE"),
            props: {
              options: ACCESS_CHANGE_KINDS.map((kind) => ({
                label: t(KIND_KEYS[kind]),
                value: kind,
              })),
            },
          },
        ]}
        values={{
          search: { selected: searchField, value: q.historySearch },
          environments: q.historyEnvironments,
          changes: q.historyChanges,
        }}
        defaultValues={{ search: { selected: "name", value: "" }, environments: [], changes: [] }}
        onChange={onFilterChange}
        onReset={onReset}
      />
    </div>
  );

  const footer = (
    <p className="text-xs text-medium-emphasis">{t("ACCESS_HISTORY.BEFORE_HISTORY_NOTE")}</p>
  );

  const body = () => {
    // The entries are worked out with the list of actions: wait for it (an unreadable list still shows them).
    if (history.isLoading || featuresQuery.isLoading) return <LoadingRows />;
    if (failed) {
      return (
        <div role="alert" className="flex flex-col items-start gap-3 py-6">
          <p className="text-sm">{t("ACCESS_HISTORY.COULD_NOT_LOAD")}</p>
          <Button variant="outline" onClick={() => void history.refetch()}>
            {t("PROJECT_ACCESS.TRY_AGAIN")}
          </Button>
        </div>
      );
    }
    if (entries.length === 0 && !filtered) {
      return (
        <EmptyState
          icon={History}
          title={t("ACCESS_HISTORY.EMPTY_TITLE")}
          description={`${t("ACCESS_HISTORY.EMPTY_DESCRIPTION")} ${t("ACCESS_HISTORY.BEFORE_HISTORY_NOTE")}`}
        />
      );
    }
    if (entries.length === 0) {
      return (
        <div className="flex flex-col items-center gap-3 py-10">
          <p className="text-sm">{t("ACCESS_HISTORY.NO_MATCH")}</p>
          <Button variant="outline" onClick={onReset}>
            {t("ACCESS_HISTORY.RESET")}
          </Button>
        </div>
      );
    }
    return (
      <>
        <div className="hidden md:block">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t("ACCESS_HISTORY.COLUMN_WHEN")}</TableHead>
                <TableHead>{t("ACCESS_HISTORY.COLUMN_PERSON")}</TableHead>
                <TableHead>{t("ACCESS_HISTORY.COLUMN_WHAT_CHANGED")}</TableHead>
                <TableHead>{t("ACCESS_HISTORY.COLUMN_ENVIRONMENTS")}</TableHead>
                <TableHead>{t("ACCESS_HISTORY.COLUMN_CHANGED_BY")}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {views.map(({ entry, view }) => (
                <TableRow key={entry.itemId} className="align-top">
                  <TableCell>
                    <When value={entry.createdDate} />
                  </TableCell>
                  <TableCell className="max-w-56">
                    <PersonCell entry={entry} view={view} />
                  </TableCell>
                  <TableCell className="min-w-64">
                    <WhatChanged
                      entry={entry}
                      view={view}
                      open={open.has(entry.itemId)}
                      onToggle={() => toggle(entry.itemId)}
                    />
                  </TableCell>
                  <TableCell>
                    <EnvironmentLabels labels={view.environments} />
                  </TableCell>
                  <TableCell className="max-w-56 break-words">{view.changedBy}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
        <ul className="flex flex-col gap-3 md:hidden">
          {views.map(({ entry, view }) => (
            <li key={entry.itemId} className="flex flex-col gap-2 rounded-lg border p-3 text-sm">
              <PersonCell entry={entry} view={view} />
              <When value={entry.createdDate} />
              <WhatChanged
                entry={entry}
                view={view}
                open={open.has(entry.itemId)}
                onToggle={() => toggle(entry.itemId)}
              />
              <EnvironmentLabels labels={view.environments} />
              <p className="break-words text-medium-emphasis">
                {t("ACCESS_HISTORY.CHANGED_BY", { person: view.changedBy })}
              </p>
            </li>
          ))}
        </ul>
      </>
    );
  };

  const loading = history.isLoading || featuresQuery.isLoading;
  const showFooter = !loading && !failed && (entries.length > 0 || filtered);

  return (
    <Card>
      <CardHeader>{toolbar}</CardHeader>
      <CardContent className="flex flex-col gap-4">
        {body()}
        {!loading && !failed && entries.length > 0 && (
          <div className="flex justify-end">
            <Pagination
              page={q.historyPage}
              pageSize={q.historyPageSize}
              totalCount={totalCount}
              onChange={(page) => void setQueryParams({ historyPage: page })}
              onPageSizeChange={(pageSize) =>
                void setQueryParams({ historyPageSize: pageSize, historyPage: 0 })
              }
            />
          </div>
        )}
        {showFooter && footer}
      </CardContent>
    </Card>
  );
};
