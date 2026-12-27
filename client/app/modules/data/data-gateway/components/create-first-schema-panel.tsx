"use client";

import { Button } from "@/components/ui-kits/button/button";
import { useCan } from "@/lib/feature-access/feature-access-context";
import { cn } from "@/lib/utils";
import { CornerDownRight, Database, Plus, Upload } from "lucide-react";
import { useT, tStatic } from "@seliseblocks/genesis-os/i18n";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";

const KINDS = [
  {
    kind: "Entity" as const,
    get title() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "CREATE_FIRST_SCHEMA_PANEL.ENTITY"); },
    get description() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "CREATE_FIRST_SCHEMA_PANEL.A_TOP_LEVEL_RECORD_WITH_ITS"); },
    get examples() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "CREATE_FIRST_SCHEMA_PANEL.ORDER_CUSTOMER_PRODUCT"); },
    icon: Database,
    border: "border-primary/30",
    background: "bg-primary/5 hover:bg-primary/10",
    iconTint: "bg-primary/10 text-primary",
  },
  {
    kind: "DTO" as const,
    get title() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "CREATE_FIRST_SCHEMA_PANEL.CHILD"); },
    get description() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "CREATE_FIRST_SCHEMA_PANEL.A_REUSABLE_SHAPE_NESTED_INSIDE_AN"); },
    get examples() { return tStatic(DATA_GATEWAY_SCHEMA_MODULE, "CREATE_FIRST_SCHEMA_PANEL.ORDERITEM_ADDRESS_TAXLINE"); },
    icon: CornerDownRight,
    border: "border-border/40",
    background: "hover:bg-muted/20",
    iconTint: "bg-muted text-muted-foreground",
  },
];

/**
 * The desktop main panel when nothing is selected — either the project has
 * no schemas at all, or it has some and none is picked yet. Both land here
 * rather than the old bare "select a schema" text, matching the board's own
 * first-run canvas; only the heading and intro differ between the two.
 *
 * Adding a schema needs `data-gateway::edit`, importing one `data-gateway::transfer` (SPEC37 H13):
 * a member without them is told what the page shows, not invited to add.
 */
export function CreateFirstSchemaPanel({
  hasSchemas,
  onCreateSchema,
  onImportSchema,
}: {
  hasSchemas: boolean;
  onCreateSchema: (kind?: "Entity" | "DTO") => void;
  onImportSchema: () => void;
}) {
  const { t } = useT(DATA_GATEWAY_SCHEMA_MODULE);
  const can = useCan();
  const canEdit = can("data-gateway", "edit");
  const canImport = can("data-gateway", "transfer");

  let heading = hasSchemas ? t("CREATE_FIRST_SCHEMA_PANEL.SELECT_A_SCHEMA_OR_ADD_A") : t("CREATE_FIRST_SCHEMA_PANEL.CREATE_YOUR_FIRST_SCHEMA");
  let intro = hasSchemas ? t("CREATE_FIRST_SCHEMA_PANEL.OPEN_A_SCHEMA_FROM_THE_LIST") : t("CREATE_FIRST_SCHEMA_PANEL.A_SCHEMA_DEFINES_ONE_SHAPE_OF");
  if (!canEdit) {
    heading = hasSchemas ? t("CREATE_FIRST_SCHEMA_PANEL.SELECT_A_SCHEMA") : t("CREATE_FIRST_SCHEMA_PANEL.NO_SCHEMAS_YET");
    intro = hasSchemas ? t("CREATE_FIRST_SCHEMA_PANEL.OPEN_A_SCHEMA_TO_SEE") : t("CREATE_FIRST_SCHEMA_PANEL.WHAT_A_SCHEMA_IS");
  }

  return (
    <div className="flex flex-1 items-start justify-center rounded-sm border border-border/40 bg-card p-8">
      <div className="mt-[8vh] flex w-full max-w-2xl flex-col items-center text-center">
        <div className="flex h-[52px] w-[52px] items-center justify-center rounded-2xl bg-primary/10 text-primary">
          <Database className="h-6 w-6" aria-hidden />
        </div>

        <h2 className="mt-4 text-xl font-semibold text-foreground">
          {heading}
        </h2>
        <p className="mt-2 max-w-md text-sm leading-relaxed text-muted-foreground">
          {intro}
        </p>

        {canEdit && (
          <div className="mt-6 flex w-full flex-col gap-3 sm:flex-row">
            {KINDS.map(({ kind, title, description, examples, icon: Icon, border, background, iconTint }) => (
              <button
                key={kind}
                type="button"
                onClick={() => onCreateSchema(kind)}
                className={cn(
                  // rounded-sm, matching every other card in the shell — these
                  // were the only rounded-lg surfaces on the page.
                  "dg-interactive flex flex-1 flex-col items-start rounded-sm border p-4 text-left hover:ring-2 hover:ring-primary/15 focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-primary/40",
                  border,
                  background,
                )}
              >
                <span className="flex w-full items-center gap-2.5">
                  <span
                    className={cn(
                      "flex h-8 w-8 shrink-0 items-center justify-center rounded-[9px]",
                      iconTint,
                    )}
                  >
                    <Icon className="h-4 w-4" aria-hidden />
                  </span>
                  <span className="text-sm font-semibold text-foreground">{title}</span>
                </span>
                <span className="mt-2.5 text-xs leading-relaxed text-muted-foreground">
                  {description}
                </span>
                <span className="mt-2.5 font-mono text-[11px] text-muted-foreground/60">
                  {examples}
                </span>
              </button>
            ))}
          </div>
        )}

        {(canEdit || canImport) && (
          <div className="mt-6 flex items-center gap-3">
            {canEdit && (
              <Button className="gap-1.5" onClick={() => onCreateSchema()}>
                <Plus className="h-4 w-4" aria-hidden />
                {t("CREATE_FIRST_SCHEMA_PANEL.NEW_SCHEMA")}
              </Button>
            )}
            {canEdit && canImport && (
              <span className="text-xs text-muted-foreground/60">{t("CREATE_FIRST_SCHEMA_PANEL.OR")}</span>
            )}
            {canImport && (
              <Button variant="outline" className="gap-1.5" onClick={onImportSchema}>
                <Upload className="h-4 w-4" aria-hidden />
                {t("CREATE_FIRST_SCHEMA_PANEL.IMPORT_FROM_FILE")}
              </Button>
            )}
          </div>
        )}
      </div>
    </div>
  );
}
