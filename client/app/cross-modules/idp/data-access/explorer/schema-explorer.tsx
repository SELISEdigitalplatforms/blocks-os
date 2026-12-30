import { TransferSelectAll, TransferSelectRow } from "@/components/data-transfer";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";
import { Database, PanelLeftOpen, Search } from "lucide-react";
import { PLATFORM_SERVICES, type PlatformSchema } from "../data-access.service";
import { AccessTierDot } from "../gateway/components/primitives";
import { schemaExposure } from "./explorer-utils";

const I18N_MODULE = "os.idp.explorer";

const SERVICE_FILTERS = ["all", ...PLATFORM_SERVICES];

/** Schemas the explorer lists: the service filter, then a name search. */
export function filterSchemas(schemas: PlatformSchema[], service: string, search: string) {
  const keyword = search.trim().toLowerCase();
  return schemas.filter(
    (schema) =>
      (service === "all" || schema.service === service) &&
      (!keyword ||
        schema.schemaName.toLowerCase().includes(keyword) ||
        schema.collectionName.toLowerCase().includes(keyword)),
  );
}

const SKELETON_ROWS = Array.from({ length: 12 }, (_, row) => `schema-skeleton-${row}`);

const SchemaListSkeleton = () => (
  <div className="space-y-1">
    {SKELETON_ROWS.map((key) => (
      <Skeleton key={key} className="h-[34px] w-full rounded-md" />
    ))}
  </div>
);

/** The schemas ticked for Export, and how to change them. */
type ExportSelection = {
  selectedIds: ReadonlySet<string>;
  onSelectedIdsChange: (ids: Set<string>) => void;
};

function SchemaRow({
  schema,
  isSelected,
  onSelect,
  selection,
}: Readonly<{
  schema: PlatformSchema;
  isSelected: boolean;
  onSelect: (id: string) => void;
  selection: ExportSelection;
}>) {
  const exposure = schemaExposure(schema);
  return (
    <div
      className={cn(
        "dg-interactive relative flex h-[34px] w-full items-center gap-2.5 rounded-md pl-2.5",
        isSelected
          ? "bg-primary/10 text-primary"
          : "text-foreground/80 hover:bg-muted/40 hover:text-foreground",
      )}
    >
      {isSelected && (
        <span className="absolute inset-y-2 left-0 w-[2.5px] rounded-r-sm bg-primary" />
      )}
      <TransferSelectRow
        id={schema.id}
        name={schema.schemaName}
        selectedIds={selection.selectedIds}
        onChange={selection.onSelectedIdsChange}
      />
      <button
        type="button"
        onClick={() => onSelect(schema.id)}
        aria-current={isSelected ? "true" : undefined}
        title={`${schema.schemaName} · ${schema.collectionName}`}
        className="flex h-full min-w-0 flex-1 cursor-pointer items-center gap-2.5 rounded-md pr-2.5 text-left focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40"
      >
        <span
          className={cn(
            "min-w-0 flex-1 truncate text-[13px]",
            isSelected ? "font-semibold" : "font-normal",
          )}
        >
          {schema.schemaName}
        </span>
        {exposure && <AccessTierDot tier={exposure.tier} title={exposure.reason} />}
        <span
          className={cn(
            "shrink-0 text-[11px]",
            isSelected ? "text-primary/60" : "text-muted-foreground/70",
          )}
        >
          {schema.service}
        </span>
      </button>
    </div>
  );
}

/** The list area: skeleton while loading, the rows, or why there are none. */
function SchemaList({
  isLoading,
  schemas,
  isFilteredOrSearched,
  selectedSchemaId,
  onSelectSchema,
  selection,
}: Readonly<{
  isLoading: boolean;
  schemas: PlatformSchema[];
  isFilteredOrSearched: boolean;
  selectedSchemaId?: string | null;
  onSelectSchema: (id: string) => void;
  selection: ExportSelection;
}>) {
  const { t } = useT(I18N_MODULE);
  if (isLoading) return <SchemaListSkeleton />;
  if (schemas.length > 0) {
    return (
      <>
        {schemas.map((schema) => (
          <SchemaRow
            key={schema.id}
            schema={schema}
            isSelected={schema.id === selectedSchemaId}
            onSelect={onSelectSchema}
            selection={selection}
          />
        ))}
      </>
    );
  }
  if (isFilteredOrSearched) {
    return (
      <div className="flex h-full items-center justify-center py-8 text-sm text-muted-foreground/60">
        {t("SCHEMA_EXPLORER.NO_SCHEMAS_FOUND")}
      </div>
    );
  }
  return (
    <div className="flex h-full flex-col items-center justify-center gap-3 px-6 py-8 text-center">
      <div className="flex h-10 w-10 items-center justify-center rounded-[11px] border border-dashed border-border/60 text-muted-foreground/40">
        <Database className="h-[19px] w-[19px]" aria-hidden />
      </div>
      <p className="text-[12.5px] leading-relaxed text-muted-foreground/70">
        {t("SCHEMA_EXPLORER.NO_PLATFORM_SCHEMAS")}
        <br />
        {t("SCHEMA_EXPLORER.NO_PLATFORM_SCHEMAS_HINT")}
      </p>
    </div>
  );
}

/**
 * The explorer column: the Data Gateway's schema list, read-only. Filtering by
 * service replaces its Entity/Child filter (every platform schema is an entity),
 * and the whole list arrives in one call, so there is no paging.
 */
export function SchemaExplorer({
  schemas,
  isLoading,
  service,
  search,
  selectedSchemaId,
  onServiceChange,
  onSearchChange,
  onSelectSchema,
  selectedIds,
  onSelectedIdsChange,
}: Readonly<
  {
    schemas: PlatformSchema[];
    isLoading: boolean;
    service: string;
    search: string;
    selectedSchemaId?: string | null;
    onServiceChange: (service: string) => void;
    onSearchChange: (search: string) => void;
    onSelectSchema: (id: string) => void;
  } & ExportSelection
>) {
  const { t } = useT(I18N_MODULE);
  const visible = filterSchemas(schemas, service, search);
  const isFilteredOrSearched = service !== "all" || search.trim().length > 0;

  return (
    <div className="relative flex h-full w-full min-w-0 flex-col overflow-hidden rounded-sm border border-border/40 bg-card">
      <div className="flex h-11 shrink-0 items-center gap-2 border-b border-border/40 pl-4 pr-2">
        {!isLoading && (
          <TransferSelectAll
            shownIds={visible.map((schema) => schema.id)}
            selectedIds={selectedIds}
            onChange={onSelectedIdsChange}
          />
        )}
        <h2 className="text-xs font-semibold uppercase tracking-wide text-foreground">
          {t("SCHEMA_EXPLORER.TITLE")}
        </h2>
        {!isLoading && (
          <span
            className="text-[11px] text-muted-foreground"
            aria-label={t("SCHEMA_EXPLORER.SCHEMA_COUNT", { count: visible.length })}
          >
            {visible.length}
          </span>
        )}
      </div>

      <div className="shrink-0 border-b border-border/40 px-2.5 py-2">
        <div className="dg-interactive flex h-[30px] items-center gap-2 rounded-md border border-border/40 bg-muted/20 px-2.5 focus-within:border-primary/40 focus-within:ring-2 focus-within:ring-primary/20">
          <Search className="h-3.5 w-3.5 shrink-0 text-muted-foreground" aria-hidden />
          <input
            type="text"
            value={search}
            onChange={(event) => onSearchChange(event.target.value)}
            placeholder={t("SCHEMA_EXPLORER.SEARCH_PLACEHOLDER")}
            aria-label={t("SCHEMA_EXPLORER.SEARCH_LABEL")}
            className="min-w-0 flex-1 bg-transparent text-xs text-foreground outline-hidden placeholder:text-muted-foreground/60"
          />
        </div>
      </div>

      <div className="flex shrink-0 flex-wrap gap-1.5 border-b border-border/40 px-2.5 py-2">
        {SERVICE_FILTERS.map((value) => {
          const active = service === value;
          return (
            <button
              key={value}
              type="button"
              aria-pressed={active}
              onClick={() => onServiceChange(value)}
              className={cn(
                "dg-interactive h-[25px] rounded-full border px-2.5 text-[11px] focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40",
                active
                  ? "border-primary/30 bg-primary/10 font-semibold text-primary"
                  : "border-border/40 font-medium text-muted-foreground hover:text-foreground",
              )}
            >
              {value === "all" ? t("common:ALL") : value}
            </button>
          );
        })}
      </div>

      <div className="flex-1 overflow-auto px-2 py-1.5">
        <SchemaList
          isLoading={isLoading}
          schemas={visible}
          isFilteredOrSearched={isFilteredOrSearched}
          selectedSchemaId={selectedSchemaId}
          onSelectSchema={onSelectSchema}
          selection={{ selectedIds, onSelectedIdsChange }}
        />
      </div>
    </div>
  );
}

/** The collapsed explorer while the access inspector is open: an initial per schema. */
export function SchemaRail({
  schemas,
  selectedSchemaId,
  onSelectSchema,
  onExpand,
}: Readonly<{
  schemas: PlatformSchema[];
  selectedSchemaId?: string | null;
  onSelectSchema: (id: string) => void;
  onExpand: () => void;
}>) {
  const { t } = useT(I18N_MODULE);
  return (
    <div className="flex h-full w-full shrink-0 flex-col items-center overflow-hidden rounded-sm border border-border/40 bg-card">
      <div className="flex h-11 w-full shrink-0 items-center justify-center border-b border-border/40">
        <button
          type="button"
          onClick={onExpand}
          aria-label={t("SCHEMA_RAIL.SHOW_LIST")}
          className="dg-interactive flex h-[26px] w-[26px] shrink-0 items-center justify-center rounded-md text-muted-foreground hover:bg-muted hover:text-foreground focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40"
        >
          <PanelLeftOpen className="h-4 w-4" aria-hidden />
        </button>
      </div>
      <div className="flex min-h-0 flex-1 flex-col items-center gap-1.5 overflow-y-auto py-2">
        {schemas.map((schema) => {
          const isSelected = schema.id === selectedSchemaId;
          return (
            <button
              key={schema.id}
              type="button"
              title={schema.schemaName}
              aria-label={schema.schemaName}
              aria-current={isSelected ? "true" : undefined}
              onClick={() => onSelectSchema(schema.id)}
              className={cn(
                "dg-interactive relative flex h-[34px] w-[34px] shrink-0 items-center justify-center rounded-md text-[12px] font-semibold focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40",
                isSelected
                  ? "bg-primary/10 text-primary"
                  : "text-muted-foreground/70 hover:bg-muted/40 hover:text-foreground",
              )}
            >
              {isSelected && (
                <span className="absolute inset-y-2 left-[-9px] w-[2.5px] rounded-r-sm bg-primary" />
              )}
              {schema.schemaName.charAt(0).toUpperCase()}
            </button>
          );
        })}
      </div>
    </div>
  );
}
