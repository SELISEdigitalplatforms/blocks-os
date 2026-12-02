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
      <Skeleton key={key} className="h-9 w-full rounded-sm" />
    ))}
  </div>
);

function SchemaRow({
  schema,
  isSelected,
  onSelect,
}: Readonly<{ schema: PlatformSchema; isSelected: boolean; onSelect: (id: string) => void }>) {
  const exposure = schemaExposure(schema);
  return (
    <button
      type="button"
      onClick={() => onSelect(schema.id)}
      aria-current={isSelected ? "true" : undefined}
      title={`${schema.schemaName} · ${schema.collectionName}`}
      className={cn(
        "dg-interactive relative flex h-9 w-full cursor-pointer items-center gap-2.5 rounded-sm px-2.5 text-left focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring",
        isSelected
          ? "bg-primary/10 text-primary hover:bg-primary/15"
          : "text-foreground/80 hover:bg-surface-warm/60 hover:text-foreground",
      )}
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
  );
}

/** The list area: skeleton while loading, the rows, or why there are none. */
function SchemaList({
  isLoading,
  schemas,
  isFilteredOrSearched,
  selectedSchemaId,
  onSelectSchema,
}: Readonly<{
  isLoading: boolean;
  schemas: PlatformSchema[];
  isFilteredOrSearched: boolean;
  selectedSchemaId?: string | null;
  onSelectSchema: (id: string) => void;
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
}: Readonly<{
  schemas: PlatformSchema[];
  isLoading: boolean;
  service: string;
  search: string;
  selectedSchemaId?: string | null;
  onServiceChange: (service: string) => void;
  onSearchChange: (search: string) => void;
  onSelectSchema: (id: string) => void;
}>) {
  const { t } = useT(I18N_MODULE);
  const visible = filterSchemas(schemas, service, search);
  const isFilteredOrSearched = service !== "all" || search.trim().length > 0;

  return (
    // One header block (title, search, service filters) over the list: no divider between them,
    // one line above the rows. Glass via the frosted scope, 12px corners like the attribute card.
    <div className="relative flex h-full w-full min-w-0 flex-col overflow-hidden rounded-md border bg-card">
      <div className="flex shrink-0 flex-col gap-3 border-b border-border px-4 pb-3 pt-4">
        <div className="flex min-h-6 items-center gap-2">
          <h2 className="text-[13px] font-bold uppercase tracking-[0.06em] text-high-emphasis">
            {t("SCHEMA_EXPLORER.TITLE")}
          </h2>
          {!isLoading && (
            <span
              className="rounded-[5px] bg-primary/15 px-1.5 text-[10px] font-semibold leading-4 tabular-nums text-primary"
              aria-label={t("SCHEMA_EXPLORER.SCHEMA_COUNT", { count: visible.length })}
            >
              {visible.length}
            </span>
          )}
        </div>

        <div className="dg-interactive flex h-9 items-center gap-2 rounded-sm border bg-background px-3 focus-within:ring-2 focus-within:ring-ring">
          <Search className="h-4 w-4 shrink-0 text-muted-foreground" aria-hidden />
          <input
            type="text"
            value={search}
            onChange={(event) => onSearchChange(event.target.value)}
            placeholder={t("SCHEMA_EXPLORER.SEARCH_PLACEHOLDER")}
            aria-label={t("SCHEMA_EXPLORER.SEARCH_LABEL")}
            className="min-w-0 flex-1 bg-transparent text-[13px] text-foreground outline-hidden placeholder:text-muted-foreground"
          />
        </div>

        <div className="flex flex-wrap gap-1.5">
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
                    : "border-border font-medium text-muted-foreground hover:text-foreground",
                )}
              >
                {value === "all" ? t("common:ALL") : value}
              </button>
            );
          })}
        </div>
      </div>

      <div className="flex-1 overflow-auto px-2 py-2">
        <SchemaList
          isLoading={isLoading}
          schemas={visible}
          isFilteredOrSearched={isFilteredOrSearched}
          selectedSchemaId={selectedSchemaId}
          onSelectSchema={onSelectSchema}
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
    <div className="flex h-full w-full shrink-0 flex-col items-center overflow-hidden rounded-md border bg-card">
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
                "dg-interactive relative flex h-9 w-9 shrink-0 items-center justify-center rounded-sm text-[12px] font-semibold focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring",
                isSelected
                  ? "bg-primary/10 text-primary hover:bg-primary/15"
                  : "text-muted-foreground/70 hover:bg-surface-warm/60 hover:text-foreground",
              )}
            >
              {schema.schemaName.charAt(0).toUpperCase()}
            </button>
          );
        })}
      </div>
    </div>
  );
}
