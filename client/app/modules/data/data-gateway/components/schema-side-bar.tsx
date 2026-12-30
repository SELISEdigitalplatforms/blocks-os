import { Button } from "@/components/ui-kits/button/button";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { NotificationData } from "@/modules/data/data-gateway/models/deployment-notification";
import { useDebounce } from "@/modules/data/hooks/use-debounce";
import { useNotificationListener } from "@/modules/data/hooks/use-notification-listener";
import { showErrorToast } from "@/hooks/use-toast";
import { cn } from "@/lib/utils";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { useQueryClient } from "@tanstack/react-query";
import { ChevronLeft, ChevronRight, CloudUpload, Database, Plus, Search } from "lucide-react";
import { useCallback, useEffect, useRef, useState } from "react";
import { useForm } from "react-hook-form";
import {
  refreshSchemaLists,
  usePendingSchemaIds,
  useSchemaList,
} from "@/modules/data/data-gateway/hooks/use-configuration";
import { ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";
import { schemaExposure } from "@/modules/data/data-gateway/utils/schema-exposure";
import {
  parseSchemaImportNotification,
  showSchemaImportFailure,
} from "@/modules/data/data-gateway/utils/schema-import-notification";
import {
  SCHEMA_LIVE_STATE_LABELS,
  schemaLiveState,
} from "@/modules/data/data-gateway/utils/schema-live-state";
import { AccessTierDot } from "@/modules/data/data-gateway/components/primitives";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";
import { useCan } from "@/lib/feature-access/feature-access-context";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

export type DataGatewayListQueryUpdate = Partial<{
  type: string;
  page: number;
  pageSize: number;
  schemaId: string | null;
}>;

type SchemaListProps = {
  onAddSchema: () => void;
  selectedSchemaId?: string | null;
  isServerActive?: boolean;
  isServerInitiating?: boolean;
  isPodStatusLoading?: boolean;
  filterType: string;
  page: number;
  pageSize: number;
  onListQueryChange: (update: DataGatewayListQueryUpdate) => void;
};

type SearchFormValues = {
  search: string;
};

const SchemaListSkeleton = () => (
  <div className="space-y-1">
    {Array.from({ length: 12 }).map((_, index) => (
      <Skeleton key={index} className="h-[34px] w-full rounded-md" />
    ))}
  </div>
);

/**
 * Entity/Child filters.
 *
 * These were a Tabs group, which promises panels that switch. Nothing switches
 * — the same list is filtered — so they are toggle buttons that say what they
 * are. Values match the server's SchemaType: 1 Entity, 2 Child.
 */
const TYPE_FILTERS = [
  {
    value: "all",
    get label() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "common:ALL");
    },
  },
  {
    value: "1",
    get label() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_SIDE_BAR.ENTITY");
    },
  },
  {
    value: "2",
    get label() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_SIDE_BAR.CHILD");
    },
  },
] as const;

const SCHEMA_TYPE_LABELS: Record<number, string> = {
  get 1() {
    return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_SIDE_BAR.ENTITY");
  },
  get 2() {
    return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "SCHEMA_SIDE_BAR.CHILD");
  },
};

export default function SchemasSidebar({
  onAddSchema,
  selectedSchemaId: externalSelectedSchemaId,
  filterType,
  page,
  pageSize,
  onListQueryChange,
}: SchemaListProps) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  // Adding a schema needs `data-gateway::edit` (SPEC37 H13).
  const canEdit = useCan()("data-gateway", "edit");
  const queryClient = useQueryClient();

  const { register, watch } = useForm<SearchFormValues>({
    defaultValues: {
      search: "",
    },
  });

  const search = watch("search");
  const debouncedSearch = useDebounce(search, 500);
  const selectedProject = useProjectStore().selectedProject;
  const projectKey = selectedProject?.tenantId || "";
  const [internalSelectedSchemaId, setInternalSelectedSchemaId] = useState<string | null>(null);

  // Use external selected schema ID if provided, otherwise use internal state
  const selectedSchemaId =
    externalSelectedSchemaId !== undefined ? externalSelectedSchemaId : internalSelectedSchemaId;

  // Sync internal state with external selected schema ID
  useEffect(() => {
    if (externalSelectedSchemaId !== undefined) {
      setInternalSelectedSchemaId(externalSelectedSchemaId);
    }
  }, [externalSelectedSchemaId]);

  const prevDebouncedRef = useRef<string | undefined>(undefined);
  useEffect(() => {
    if (prevDebouncedRef.current === undefined) {
      prevDebouncedRef.current = debouncedSearch;
      return;
    }
    if (prevDebouncedRef.current === debouncedSearch) return;
    prevDebouncedRef.current = debouncedSearch;
    onListQueryChange({ page: 1 });
  }, [debouncedSearch, onListQueryChange]);

  const { data: schemaListQuery } = useSchemaList({
    keyword: debouncedSearch,
    projectKey: projectKey,
    pageNo: page,
    pageSize,
    schemaType: filterType == "all" ? "" : filterType,
  });
  const pendingSchemaIds = usePendingSchemaIds(projectKey);

  const handleImportSchemaNotification = useCallback(
    (notificationData: NotificationData) => {
      try {
        const message = parseSchemaImportNotification(notificationData);

        if (!message) return;

        if (message.IsSuccess) {
          queryClient.invalidateQueries({
            queryKey: ["unadapted-change-logs"],
          });
          // The Worker has now written the imported schemas, so the lists can show them.
          refreshSchemaLists(queryClient, projectKey);
        } else if (message.IsSuccess === false) {
          showSchemaImportFailure(message);
        }
      } catch (error) {
        console.error(error);
        showErrorToast({
          errors: t("SCHEMA_SIDE_BAR.ERROR_PROCESSING_IMPORT_SCHEMA"),
        });
      }
    },
    [queryClient, t, projectKey],
  );

  useNotificationListener("schema-import", handleImportSchemaNotification);

  // Server-side filtering is now applied, so we use the data directly
  const schemas =
    schemaListQuery?.data?.items?.map((schema: ISchemaDetails) => ({
      ...schema,
    })) ?? [];

  const handlePrev = () => {
    onListQueryChange({ page: page - 1 });
  };

  const handleNext = () => {
    onListQueryChange({ page: page + 1 });
  };

  const handleSelectSchema = (id: string) => {
    setInternalSelectedSchemaId(id);
    onListQueryChange({ schemaId: id });
  };

  const totalCount = schemaListQuery?.data?.totalCount || 0;
  // "No schemas yet" only applies to a genuinely empty project — a search or
  // filter with no matches gets its own message instead, since "nothing here
  // yet" would be misleading once schemas actually exist.
  const isFilteredOrSearched = filterType !== "all" || debouncedSearch.trim().length > 0;
  const emptyListState = isFilteredOrSearched ? "filtered-empty" : "empty";
  let listState: "loading" | "list" | "filtered-empty" | "empty" = emptyListState;
  if (!schemaListQuery?.data) listState = "loading";
  else if (schemas.length > 0) listState = "list";

  return (
    // Width comes from the explorer column in `SchemaDetailsPage`, which is
    // the thing that animates it. Declaring 264px here as well is how the
    // panel ends up re-wrapping its own contents while that column collapses.
    <div className="relative flex h-full w-full min-w-0 flex-col overflow-hidden rounded-sm border border-border/40 bg-card">
      {/* Header */}
      <div className="flex h-11 shrink-0 items-center gap-2 border-b border-border/40 pl-4 pr-2">
        <h2 className="text-xs font-semibold uppercase tracking-wide text-foreground">
          {t("SCHEMA_SIDE_BAR.SCHEMAS")}
        </h2>
        {schemaListQuery?.data && (
          <span
            className="text-[11px] text-muted-foreground"
            aria-label={t("SCHEMA_SIDE_BAR.TOTALCOUNT_SCHEMAS", { totalCount })}
          >
            {totalCount}
          </span>
        )}
        <div className="flex-1" />
        {canEdit && (
          <Button
            size="sm"
            className="h-[26px] shrink-0 gap-1 px-2.5 text-xs"
            onClick={onAddSchema}
          >
            <Plus className="h-3.5 w-3.5" />
            {t("common:ADD")}
          </Button>
        )}
      </div>

      {/* Filter by name */}
      <div className="shrink-0 border-b border-border/40 px-2.5 py-2">
        <div className="flex h-[30px] items-center gap-2 dg-interactive rounded-md border border-border/40 bg-muted/20 px-2.5 focus-within:border-primary/40 focus-within:ring-2 focus-within:ring-primary/20">
          <Search className="h-3.5 w-3.5 shrink-0 text-muted-foreground" aria-hidden />
          <input
            type="text"
            placeholder={t("SCHEMA_SIDE_BAR.SEARCH_SCHEMAS")}
            aria-label={t("SCHEMA_SIDE_BAR.SEARCH_SCHEMAS_2")}
            className="min-w-0 flex-1 bg-transparent text-xs text-foreground outline-hidden placeholder:text-muted-foreground/60"
            {...register("search")}
          />
        </div>
      </div>

      {/* Type filter */}
      <div className="flex shrink-0 gap-1.5 border-b border-border/40 px-2.5 py-2">
        {TYPE_FILTERS.map(({ value, label }) => {
          const active = filterType === value;
          return (
            <button
              key={value}
              type="button"
              aria-pressed={active}
              onClick={() => onListQueryChange({ type: value, page: 1 })}
              className={cn(
                "dg-interactive h-[25px] rounded-full border px-2.5 text-[11px] focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40",
                active
                  ? "border-primary/30 bg-primary/10 font-semibold text-primary"
                  : "border-border/40 font-medium text-muted-foreground hover:text-foreground",
              )}
            >
              {label}
            </button>
          );
        })}
      </div>

      {/* Schema list */}
      <div className="flex-1 overflow-auto px-2 py-1.5">
        {listState === "loading" && <SchemaListSkeleton />}
        {listState === "list" &&
          schemas.map((schema: ISchemaDetails) => {
            const isSelected = schema.id === selectedSchemaId;
            const exposure = schemaExposure(schema);
            const typeLabel = SCHEMA_TYPE_LABELS[schema.schemaType] ?? "";
            // Reference count used to be a badge behind the Child filter. The
            // row has no room for it in a flat list, so it rides the tooltip.
            const references = schema.totalSchemaReferences
              ? t("SCHEMA_SIDE_BAR.SCHEMANAME_TOTALSCHEMAREFERENCES", {
                  schemaName: schema.schemaName,
                  totalSchemaReferences: schema.totalSchemaReferences,
                })
              : schema.schemaName;
            // What the live version serves differs from these drafts.
            const liveState = schemaLiveState(schema, pendingSchemaIds);
            const rowTitle = liveState
              ? `${references} · ${SCHEMA_LIVE_STATE_LABELS[liveState]}`
              : references;

            return (
              <button
                key={schema.schemaName}
                type="button"
                onClick={() => handleSelectSchema(schema.id)}
                aria-current={isSelected ? "true" : undefined}
                title={rowTitle}
                className={cn(
                  "dg-interactive relative flex h-[34px] w-full cursor-pointer items-center gap-2.5 rounded-md px-2.5 text-left focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40",
                  isSelected
                    ? "bg-primary/10 text-primary"
                    : "text-foreground/80 hover:bg-muted/40 hover:text-foreground",
                )}
              >
                {isSelected && (
                  <span className="absolute inset-y-2 left-0 w-[2.5px] rounded-r-sm bg-primary" />
                )}
                <span
                  className={cn(
                    "min-w-0 flex-1 truncate text-[13px]",
                    isSelected ? "font-semibold" : "font-normal",
                  )}
                >
                  {schema.schemaName}
                </span>
                {exposure && <AccessTierDot tier={exposure.tier} title={exposure.reason} />}
                {/* An icon, not a dot: the access tier is already a dot, and
                    its User tier is the same amber. */}
                {liveState === "unpublished" && (
                  <CloudUpload
                    className="h-3 w-3 shrink-0 text-warning-500"
                    aria-label={SCHEMA_LIVE_STATE_LABELS.unpublished}
                  />
                )}
                {/* Not live takes the type label's place to keep the row narrow. */}
                {liveState === "not-live" ? (
                  <span className="shrink-0 rounded-full border border-warning-500/50 bg-warning-100 px-1.5 text-[10.5px] font-medium leading-4 text-warning-800">
                    {SCHEMA_LIVE_STATE_LABELS["not-live"]}
                  </span>
                ) : (
                  <span
                    className={cn(
                      "shrink-0 text-[11px]",
                      isSelected ? "text-primary/60" : "text-muted-foreground/70",
                    )}
                  >
                    {typeLabel}
                  </span>
                )}
              </button>
            );
          })}
        {listState === "filtered-empty" && (
          <div className="flex h-full items-center justify-center py-8 text-sm text-muted-foreground/60">
            {t("SCHEMA_SIDE_BAR.NO_SCHEMAS_FOUND")}
          </div>
        )}
        {listState === "empty" && (
          <div className="flex h-full flex-col items-center justify-center gap-3 px-6 py-8 text-center">
            <div className="flex h-10 w-10 items-center justify-center rounded-[11px] border border-dashed border-border/60 text-muted-foreground/40">
              <Database className="h-[19px] w-[19px]" aria-hidden />
            </div>
            <p className="text-[12.5px] leading-relaxed text-muted-foreground/70">
              {t("SCHEMA_SIDE_BAR.NO_SCHEMAS_YET")}
              <br />
              {t("SCHEMA_SIDE_BAR.THEY_WILL_BE_LISTED_HERE")}
            </p>
          </div>
        )}
      </div>

      {schemaListQuery?.data && totalCount > pageSize && (
        <div className="flex h-[38px] shrink-0 items-center gap-1.5 border-t border-border/40 pl-3 pr-2 text-[11px] text-muted-foreground">
          <p>
            {t("SCHEMA_SIDE_BAR.FROM_TO_OF_TOTAL", {
              from: (page - 1) * pageSize + 1,
              to: Math.min(page * pageSize, totalCount),
              total: totalCount,
            })}
          </p>
          <div className="flex-1" />
          <Button
            variant="outline"
            size="icon"
            aria-label={t("SCHEMA_SIDE_BAR.PREVIOUS_PAGE")}
            onClick={handlePrev}
            disabled={page <= 1}
            className="h-6 w-6 rounded-md border-border/40 disabled:opacity-30"
          >
            <ChevronLeft className="h-3.5 w-3.5" />
          </Button>
          <Button
            variant="outline"
            size="icon"
            aria-label={t("SCHEMA_SIDE_BAR.NEXT_PAGE")}
            onClick={handleNext}
            disabled={page * pageSize >= totalCount}
            className="h-6 w-6 rounded-md border-border/40 disabled:opacity-30"
          >
            <ChevronRight className="h-3.5 w-3.5" />
          </Button>
        </div>
      )}
    </div>
  );
}
