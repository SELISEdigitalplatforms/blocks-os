import { useId, useMemo, useState } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { ImportDiffEditor } from "@/components/import-review";
import { Button } from "@/components/ui-kits/button/button";
import type { ISchemaImportPreviewRow } from "@/modules/data/data-gateway/models/schema-import-export-notification";
import { compareJsonTexts } from "@/modules/data/data-gateway/components/import-schema/change-values";

/** Proxy's Compare JSON height. */
const COMPARE_JSON_HEIGHT = 320;

/** Whether a row offers Compare JSON: a changed row with both sides, or one left out by a size cap (spec #132 §4). */
export const hasCompareJson = (row: ISchemaImportPreviewRow): boolean =>
  row.status === "changed" &&
  ((typeof row.currentJson === "string" && typeof row.incomingJson === "string") ||
    row.compareJsonOmitted === true);

const CompareJsonDiff = ({
  name,
  currentJson,
  incomingJson,
}: {
  name: string;
  currentJson: string;
  incomingJson: string;
}) => {
  const { t } = useT("data.gateway.schema");
  // Pretty-printed when opened, again only when a refreshed review brings other JSON.
  const { original, modified } = useMemo(
    () => compareJsonTexts(currentJson, incomingJson),
    [currentJson, incomingJson],
  );
  return (
    <ImportDiffEditor
      original={original}
      modified={modified}
      language="json"
      height={COMPARE_JSON_HEIGHT}
      originalAriaLabel={t("IMPORT_SCHEMA_MODAL.CURRENT_SCHEMA", { name })}
      modifiedAriaLabel={t("IMPORT_SCHEMA_MODAL.INCOMING_SCHEMA", { name })}
    />
  );
};

/** A changed schema's whole compared state, mine against incoming, as one diff on demand. Never opens by itself. */
export const ImportCompareJson = ({ row }: { row: ISchemaImportPreviewRow }) => {
  const { t } = useT("data.gateway.schema");
  const [open, setOpen] = useState(false);
  const contentId = useId();
  if (!hasCompareJson(row)) return null;
  const { currentJson, incomingJson } = row;
  return (
    <div className="flex min-w-0 flex-col gap-1.5">
      <Button
        type="button"
        size="xs"
        variant="ghost"
        className="w-fit"
        aria-expanded={open}
        aria-controls={contentId}
        // The name starts with the visible text in both states (WCAG 2.5.3, label in name).
        aria-label={
          open
            ? t("IMPORT_SCHEMA_MODAL.HIDE_JSON_FOR", { label: row.schemaName })
            : t("IMPORT_SCHEMA_MODAL.COMPARE_JSON_FOR", { name: row.schemaName })
        }
        onClick={() => setOpen((current) => !current)}
      >
        {open ? t("IMPORT_SCHEMA_MODAL.HIDE_JSON") : t("IMPORT_SCHEMA_MODAL.COMPARE_JSON")}
      </Button>
      <div id={contentId}>
        {open &&
          (typeof currentJson === "string" && typeof incomingJson === "string" ? (
            <CompareJsonDiff
              name={row.schemaName}
              currentJson={currentJson}
              incomingJson={incomingJson}
            />
          ) : (
            <p className="text-xs text-medium-emphasis">
              {t("IMPORT_SCHEMA_MODAL.COMPARE_JSON_OMITTED")}
            </p>
          ))}
      </div>
    </div>
  );
};
