"use client";

import {
  Schema,
  SecurityTableProps,
} from "@/modules/data/data-gateway/models/security-and-performance";
import { cn } from "@/lib/utils";
import { ChevronRight, Database, ShieldOff } from "lucide-react";

import { ACCESS_LEVEL_TO_TYPE } from "@/modules/data/data-gateway/constants/schema-access-control";
import {
  piiFieldCount,
  schemaRisk,
  type SchemaRisk,
} from "@/modules/data/data-gateway/utils/security-summary";
import {
  ACCESS_TIER_LABELS,
  AccessTierBadge,
  tierFromLevel,
} from "@/modules/data/data-gateway/components/primitives";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

/**
 * View/Create/Edit/Delete, not Create/Read/Update/Delete — the verbs the
 * schema page's own access pills already use (`schema-basic-info.tsx`'s
 * `accessLevels`). This table used to spell out CRUD instead, so the same
 * four permissions read as two different vocabularies depending which screen
 * you were on. levelKey is the actual field name and unaffected by this —
 * only the label and the order (view, create, edit, delete, matching the
 * schema page's own left-to-right order) changed.
 */
const CRUD_COLUMNS = [
  {
    key: "V",
    get verb() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "common:VIEW");
    },
    levelKey: "readAccessLevel",
  },
  {
    key: "C",
    get verb() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "common:CREATE");
    },
    levelKey: "writeAccessLevel",
  },
  {
    key: "E",
    get verb() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "common:EDIT");
    },
    levelKey: "editAccessLevel",
  },
  {
    key: "D",
    get verb() {
      return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "common:DELETE");
    },
    levelKey: "deleteAccessLevel",
  },
] as const;

const SEVERITY_EDGE: Record<SchemaRisk["severity"], string> = {
  high: "bg-access-public-dot",
  medium: "bg-access-user-dot",
  low: "bg-transparent",
};

const RISK_TEXT: Record<SchemaRisk["severity"], string> = {
  high: "text-access-public-fg",
  medium: "text-access-user-fg",
  low: "text-muted-foreground",
};

const CrudCell = ({ letter, level, verb }: { letter: string; level: number; verb: string }) => {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  if (ACCESS_LEVEL_TO_TYPE[level] === undefined) {
    return (
      <span
        className="inline-flex h-[26px] w-[30px] items-center justify-center rounded-md text-[11px] text-muted-foreground/40"
        title={t("SECURITY_AND_PERFORMANCE_TABLE.VERB_NOT_SET", { verb })}
      >
        —
      </span>
    );
  }

  return (
    <AccessTierBadge
      level={level}
      shape="cell"
      title={`${verb} — ${ACCESS_TIER_LABELS[tierFromLevel(level)]}`}
    >
      {letter}
    </AccessTierBadge>
  );
};

const SecurityAndPerformanceTable = ({ schemas, onRowClick }: SecurityTableProps) => {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  if (!schemas.length) {
    return (
      <div className="flex h-full flex-col items-center justify-center gap-2 py-16 text-muted-foreground">
        <ShieldOff className="h-8 w-8 opacity-20" />
        <p className="text-sm">{t("SECURITY_AND_PERFORMANCE_TABLE.NO_SCHEMAS_TO_DISPLAY")}</p>
      </div>
    );
  }

  const piiLabel = (pii: number): string => {
    if (pii === 0) return t("SECURITY_AND_PERFORMANCE_TABLE.NONE");
    return pii === 1
      ? t("SECURITY_AND_PERFORMANCE_TABLE.1_FIELD")
      : t("SECURITY_AND_PERFORMANCE_TABLE.PII_FIELDS_2", { pii });
  };

  return (
    <div className="min-w-0 md:min-w-[760px]">
      <div
        data-grid-header=""
        className="sticky top-0 z-10 hidden h-10 items-center gap-4 border-b border-border bg-[var(--glass-solid,hsl(var(--card)))] px-5 text-[11px] font-semibold uppercase tracking-[0.08em] text-primary backdrop-blur-md md:flex"
      >
        <span className="min-w-0 flex-1">{t("SECURITY_AND_PERFORMANCE_TABLE.SCHEMA")}</span>
        <span className="w-[186px] shrink-0 whitespace-nowrap">
          {t("SECURITY_AND_PERFORMANCE_TABLE.VIEW_CREATE_EDIT_DELETE")}
        </span>
        <span className="w-[150px] shrink-0">{t("SECURITY_AND_PERFORMANCE_TABLE.EXPOSURE")}</span>
        <span className="w-[110px] shrink-0">{t("SECURITY_AND_PERFORMANCE_TABLE.PII_FIELDS")}</span>
        <span className="w-6 shrink-0" />
      </div>

      <ul>
        {schemas.map((schema: Schema) => {
          const risk = schemaRisk(schema);
          const pii = piiFieldCount(schema);

          return (
            <li key={schema.schemaName}>
              <button
                type="button"
                onClick={() => onRowClick(schema)}
                // The row reads as a long run of text; the name is what a
                // screen reader should announce for it.
                aria-label={t("SECURITY_AND_PERFORMANCE_TABLE.OPEN_SCHEMANAME", {
                  schemaName: schema.schemaName,
                })}
                className="group relative grid w-full grid-cols-[minmax(0,1fr)_auto] items-center gap-x-3 gap-y-2 border-b border-border/20 px-3 py-3 text-left transition-colors hover:bg-muted/20 md:flex md:h-[52px] md:gap-4 md:px-5 md:py-0"
              >
                <span
                  className={cn("absolute inset-y-0 left-0 w-[3px]", SEVERITY_EDGE[risk.severity])}
                  aria-hidden
                />

                <span className="flex min-w-0 flex-1 items-center gap-2.5">
                  <Database className="h-4 w-4 shrink-0 text-muted-foreground/60" aria-hidden />
                  <span className="min-w-0">
                    <span className="block truncate text-[13px] font-semibold text-foreground">
                      {schema.schemaName}
                    </span>
                    {schema.collectionName && (
                      <span className="block truncate font-mono text-[11px] text-muted-foreground">
                        {schema.collectionName}
                      </span>
                    )}
                  </span>
                </span>

                <span className="col-span-2 flex shrink-0 gap-1.5 md:w-[186px]">
                  {CRUD_COLUMNS.map(({ key, verb, levelKey }) => (
                    <CrudCell key={key} letter={key} verb={verb} level={schema[levelKey]} />
                  ))}
                </span>

                <span
                  className={cn(
                    "min-w-0 text-xs font-semibold md:w-[150px] md:shrink-0",
                    RISK_TEXT[risk.severity],
                  )}
                >
                  {risk.label}
                </span>

                <span
                  className={cn(
                    "shrink-0 text-xs md:w-[110px]",
                    pii > 0 ? "text-access-user-fg" : "text-muted-foreground/60",
                  )}
                >
                  {piiLabel(pii)}
                </span>

                <ChevronRight
                  className="hidden h-4 w-4 shrink-0 text-muted-foreground/30 transition-colors group-hover:text-muted-foreground md:block"
                  aria-hidden
                />
              </button>
            </li>
          );
        })}
      </ul>
    </div>
  );
};

export default SecurityAndPerformanceTable;
