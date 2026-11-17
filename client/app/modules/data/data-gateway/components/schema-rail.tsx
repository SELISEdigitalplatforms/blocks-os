"use client";

import { cn } from "@/lib/utils";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { PanelLeftOpen } from "lucide-react";
import { usePendingSchemaIds, useSchemaList } from "@/modules/data/data-gateway/hooks/use-configuration";
import { ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";
import { SCHEMA_LIVE_STATE_LABELS, schemaLiveState } from "@/modules/data/data-gateway/utils/schema-live-state";
import { useT } from "@seliseblocks/genesis-os/i18n";

/**
 * The collapsed Explorer — an initial per schema instead of a bare "Schemas"
 * label, so switching schemas doesn't require reopening the full list first.
 * Reads the same page of schemas `SchemasSidebar` would, since only one of
 * the two is ever mounted at a time.
 */
export function SchemaRail({
  filterType,
  page,
  pageSize,
  selectedSchemaId,
  onSelectSchema,
  onExpand,
}: {
  filterType: string;
  page: number;
  pageSize: number;
  selectedSchemaId?: string | null;
  onSelectSchema: (id: string) => void;
  onExpand: () => void;
}) {
  const { t } = useT("data.gateway.schema");
  const projectKey = useProjectStore().selectedProject?.tenantId ?? "";
  const { data: schemaListQuery } = useSchemaList({
    keyword: "",
    projectKey,
    pageNo: page,
    pageSize,
    schemaType: filterType === "all" ? "" : filterType,
  });
  const schemas = schemaListQuery?.data?.items ?? [];
  const pendingSchemaIds = usePendingSchemaIds(projectKey);

  return (
    <div className="flex h-full w-full shrink-0 flex-col items-center overflow-hidden rounded-sm border border-border/40 bg-card">
      {/* h-11 and a full-width rule, matching `SchemasSidebar`'s header — the
          two swap in the same slot, so a mismatch here reads as the panel's
          top edge stepping as it collapses. */}
      <div className="flex h-11 w-full shrink-0 items-center justify-center border-b border-border/40">
        <button
          type="button"
          onClick={onExpand}
          aria-label={t("SCHEMA_RAIL.SHOW_THE_SCHEMA_LIST")}
          className="dg-interactive flex h-[26px] w-[26px] shrink-0 items-center justify-center rounded-md text-muted-foreground hover:bg-muted hover:text-foreground focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40"
        >
          <PanelLeftOpen className="h-4 w-4" aria-hidden />
        </button>
      </div>

      <div className="flex min-h-0 flex-1 flex-col items-center gap-1.5 overflow-y-auto py-2">
        {schemas.map((schema: ISchemaDetails) => {
          const isSelected = schema.id === selectedSchemaId;
          const liveState = schemaLiveState(schema, pendingSchemaIds);
          const label = liveState
            ? `${schema.schemaName} · ${SCHEMA_LIVE_STATE_LABELS[liveState]}`
            : schema.schemaName;
          return (
            <button
              key={schema.id}
              type="button"
              title={label}
              aria-label={label}
              aria-current={isSelected ? "true" : undefined}
              onClick={() => onSelectSchema(schema.id)}
              className={cn(
                "dg-interactive relative flex h-[34px] w-[34px] shrink-0 items-center justify-center rounded-md text-[12px] font-semibold focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40",
                isSelected
                  ? "bg-primary/10 text-primary"
                  : "text-muted-foreground/70 hover:bg-muted/40 hover:text-foreground",
              )}
            >
              {/* Same 2.5px marker, inset and radius as the sidebar's selected
                  row, so the indicator stays put across the collapse. */}
              {isSelected && (
                <span className="absolute inset-y-2 left-[-9px] w-[2.5px] rounded-r-sm bg-primary" />
              )}
              {schema.schemaName.charAt(0).toUpperCase()}
              {/* No room for text here; the tooltip says which state it is. */}
              {liveState && (
                <span
                  aria-hidden
                  className="absolute right-1 top-1 h-1.5 w-1.5 rounded-full bg-warning-500"
                />
              )}
            </button>
          );
        })}
      </div>
    </div>
  );
}
