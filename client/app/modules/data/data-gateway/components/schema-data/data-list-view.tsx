"use client";

import { useState } from "react";
import { ChevronRight, EyeOff } from "lucide-react";
import { CopyToClipboardButton } from "@/components/copy-to-clipboard-button/copy-to-clipboard-button";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { withoutHidden } from "@/modules/data/data-gateway/components/schema-data/hidden-columns";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { RecordRowMenu, type RowActions } from "@/modules/data/data-gateway/components/schema-data/record-row-menu";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

interface DataListViewProps {
  data: Record<string, unknown>[];
  piiFields?: Set<string>;
  /** Fields the query needs but the user's projection left out (a forced `ItemId`). */
  hiddenColumns?: ReadonlySet<string>;
  /** Row actions; without them the cards render exactly as before. */
  rowActions?: RowActions;
}

const PII_MASK = "••••••••";

function CollapsibleNested({
  label,
  children,
  itemCount,
}: {
  label: string;
  children: React.ReactNode;
  itemCount?: number;
}) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const [open, setOpen] = useState(false);
  return (
    <div>
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        className="flex items-center gap-1 text-xs text-muted-foreground transition-colors hover:text-foreground"
      >
        <ChevronRight
          className={`h-3.5 w-3.5 shrink-0 transition-transform ${open ? "rotate-90" : ""}`}
        />
        <span>{label}</span>
        {itemCount !== undefined && (
          <span className="ml-1 text-muted-foreground/60">
            {t("DATA_LIST_VIEW.ITEM_COUNT", { count: itemCount })}
          </span>
        )}
      </button>
      {open && <div className="ml-4 mt-1 border-l border-border pl-3">{children}</div>}
    </div>
  );
}

function NestedValue({ value, depth = 0 }: { value: unknown; depth?: number }) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  if (value === null || value === undefined) {
    return <span className="italic text-muted-foreground">{t("DATA_LIST_VIEW.NULL")}</span>;
  }

  if (typeof value === "boolean") {
    return <span className="text-blue-500 dark:text-blue-400">{value ? "true" : "false"}</span>;
  }

  if (typeof value !== "object") {
    return <span className="break-all">{String(value)}</span>;
  }

  if (Array.isArray(value)) {
    if (value.length === 0) {
      return <span className="italic text-muted-foreground">[]</span>;
    }
    return (
      <CollapsibleNested label={t("DATA_LIST_VIEW.ARRAY")} itemCount={value.length}>
        <div className="space-y-2 pt-1">
          {value.map((item, idx) => (
            <div key={idx}>
              {typeof item === "object" && item !== null ? (
                <div className="rounded-md border border-border bg-muted/30 p-2">
                  <NestedRecord record={item as Record<string, unknown>} depth={depth + 1} />
                </div>
              ) : (
                <span className="break-all text-sm">{String(item)}</span>
              )}
            </div>
          ))}
        </div>
      </CollapsibleNested>
    );
  }

  const entries = Object.entries(value as Record<string, unknown>);
  return (
    <CollapsibleNested label={t("DATA_LIST_VIEW.OBJECT")} itemCount={entries.length}>
      <div className="pt-1">
        <NestedRecord record={value as Record<string, unknown>} depth={depth + 1} />
      </div>
    </CollapsibleNested>
  );
}

function NestedRecord({
  record,
  depth = 0,
  piiFields,
}: {
  record: Record<string, unknown>;
  depth?: number;
  piiFields?: Set<string>;
}) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  return (
    <div className="space-y-1.5">
      {Object.entries(record).map(([key, val]) => {
        const isPII = depth === 0 && piiFields?.has(key);
        const isNested = !isPII && val !== null && typeof val === "object";
        return (
          <div
            key={key}
            className={
              isNested ? "flex flex-col gap-0.5" : "flex flex-col gap-0.5 sm:flex-row sm:gap-2"
            }
          >
            <span className="min-w-[100px] shrink-0 text-xs font-medium text-muted-foreground">
              {key}
            </span>
            <div className="text-sm text-foreground">
              {isPII ? (
                <span className="flex items-center gap-1.5 text-muted-foreground">
                  <span>{PII_MASK}</span>
                  <Tooltip>
                    <TooltipTrigger asChild>
                      <EyeOff className="h-3.5 w-3.5 shrink-0 cursor-default" />
                    </TooltipTrigger>
                    <TooltipContent>
                      {t("DATA_LIST_VIEW.THIS_FIELD_CONTAINS_PERSONALLY")}
                    </TooltipContent>
                  </Tooltip>
                </span>
              ) : (
                <NestedValue value={val} depth={depth} />
              )}
            </div>
          </div>
        );
      })}
    </div>
  );
}

export function DataListView({ data, piiFields, hiddenColumns, rowActions }: DataListViewProps) {
  return (
    <div className="space-y-3">
      {data.map((row, index) => {
        const item = withoutHidden(row, hiddenColumns);
        const copyButton = (
          <CopyToClipboardButton textToCopy={JSON.stringify(item, null, 2)}>
            <span />
          </CopyToClipboardButton>
        );
        return (
          <div key={index} className="rounded-lg border border-border bg-card p-4 shadow-xs">
            <div className="mb-2 flex items-center justify-between gap-2">
              <span className="rounded bg-muted px-2 py-0.5 text-xs font-semibold text-muted-foreground">
                #{index + 1}
              </span>
              {rowActions ? (
                <div className="flex items-center gap-1">
                  <RecordRowMenu row={row} index={index} actions={rowActions} />
                  {copyButton}
                </div>
              ) : (
                copyButton
              )}
            </div>
            <NestedRecord record={item} piiFields={piiFields} />
          </div>
        );
      })}
    </div>
  );
}
