import { AlertTriangle } from "lucide-react";
import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import type { ISchemaImportPreviewRow } from "@/modules/data/data-gateway/models/schema-import-export-notification";
import { ImportReviewRow } from "@/modules/data/data-gateway/components/import-schema/import-review-row";
import {
  type Selection,
  toggleRow,
} from "@/modules/data/data-gateway/components/import-schema/selection";

type Props = {
  rows: ISchemaImportPreviewRow[];
  selection: Selection;
  onSelectionChange: (selection: Selection) => void;
  /** An inline error above the list (a refused selection), with its details. */
  error: { message: string; details: string[] } | null;
  disabled?: boolean;
};

/** Step 2: the summary line, one row per schema, and the announcement of rows ticked or unticked with another. */
export const ImportReviewStep = ({
  rows,
  selection,
  onSelectionChange,
  error,
  disabled,
}: Props) => {
  const { t } = useT("data.gateway.schema");
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(new Set());
  const [announcement, setAnnouncement] = useState("");
  const count = (status: ISchemaImportPreviewRow["status"]) =>
    rows.filter((row) => row.status === status).length;

  const onToggle = (name: string, checked: boolean) => {
    const change = toggleRow(rows, selection, name, checked);
    onSelectionChange(change.selection);
    setAnnouncement(
      change.alsoChanged.length === 0
        ? ""
        : t(checked ? "IMPORT_SCHEMA_MODAL.ALSO_SELECTED" : "IMPORT_SCHEMA_MODAL.ALSO_UNSELECTED", {
            names: change.alsoChanged.join(", "),
          }),
    );
  };

  const onExpand = (name: string, open: boolean) =>
    setExpanded((current) => {
      const next = new Set(current);
      if (open) next.add(name);
      else next.delete(name);
      return next;
    });

  return (
    <div className="flex min-h-0 flex-col gap-2">
      <p className="text-xs text-medium-emphasis" data-testid="import-review-summary">
        {t("IMPORT_SCHEMA_MODAL.SUMMARY", {
          count: rows.length,
          new: count("new"),
          changed: count("changed"),
          same: count("same"),
          blocked: count("blocked"),
        })}
      </p>
      {error && (
        <div
          role="alert"
          className="flex flex-col gap-1 rounded-sm border border-error/40 bg-error/5 px-3 py-2 text-xs text-error"
          data-testid="import-review-error"
        >
          <div className="flex items-start gap-2">
            <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
            <p className="break-words">{error.message}</p>
          </div>
          {error.details.length > 0 && (
            <ul className="list-disc space-y-0.5 pl-9">
              {error.details.map((detail, index) => (
                <li key={`${index}:${detail}`} className="break-words">
                  {detail}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
      <p role="status" className="sr-only" data-testid="import-review-announcement">
        {announcement}
      </p>
      <ul
        className="flex max-h-[50vh] flex-col gap-1.5 overflow-y-auto pr-1"
        aria-label={t("IMPORT_SCHEMA_MODAL.SCHEMAS_IN_FILE")}
      >
        {rows.map((row, index) => (
          <ImportReviewRow
            // A file may hold one name twice (both rows blocked), so the position is part of the key.
            key={`${index}:${row.schemaName}`}
            row={row}
            checked={selection.has(row.schemaName)}
            expanded={expanded.has(row.schemaName)}
            disabled={disabled}
            onCheckedChange={(checked) => onToggle(row.schemaName, checked)}
            onExpandedChange={(open) => onExpand(row.schemaName, open)}
          />
        ))}
      </ul>
    </div>
  );
};
