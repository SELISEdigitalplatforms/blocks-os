import { Button } from "@/components/ui-kits/button/button";
import { AlertTriangle } from "lucide-react";
import { useId } from "react";

import { describeChange, type SchemaDiff } from "@/modules/data/data-gateway/utils/schema-diff";
import { useT } from "@seliseblocks/genesis-os/i18n";

interface SchemaDirtyBarProps {
  /** Save submits the surrounding form unless a click handler is supplied. */
  onSave?: () => void;
  isValid: boolean;
  diff: SchemaDiff;
  /** No rows left: the server refuses an empty structure, so Save is held back and the bar says why. */
  isEmpty?: boolean;
  /** A confirmed save is still in flight: a second click would send a second request. */
  isSaving?: boolean;
}

/**
 * Unsaved-changes footer for the fields table.
 *
 * This was a four-line warning block above the table that appeared the moment
 * you touched a field and pushed every row down to make room — so the act of
 * editing moved the thing you were editing. It sits under the table now, next
 * to the button it is warning you about.
 *
 * The count and the summary come from the row-identity diff rather than from
 * React Hook Form's dirty flags: removing a row marks every later row dirty,
 * which would put a wrong number in front of the reader.
 */
export function SchemaDirtyBar({ onSave, isValid, diff, isEmpty = false, isSaving = false }: Readonly<SchemaDirtyBarProps>) {
  const { t } = useT("data.gateway.schema");
  const emptyMessageId = useId();
  const summary = diff.changes.map(describeChange).join(" · ");

  return (
    <div className="flex shrink-0 items-center gap-3 border-t border-border/50 bg-muted/30 px-4 py-2.5">
      <AlertTriangle className="h-4 w-4 shrink-0 text-base-warning" aria-hidden />
      <div className="min-w-0">
        <p className="text-xs font-semibold text-foreground">
          {diff.count === 1 ? t("SCHEMA_DIRTY_BAR.1_UNSAVED_CHANGE") : t("SCHEMA_DIRTY_BAR.COUNT_UNSAVED_CHANGES", { count: diff.count })}
        </p>
        {isEmpty ? (
          // <output> is a polite status region, so the reason is announced once when it appears.
          // It wraps rather than truncating, so a longer translation is never cut off.
          <output id={emptyMessageId} className="block text-[11px] text-destructive">
            {t("SCHEMA_STRUCTURE_SAVE_ERRORS.ADD_AT_LEAST_ONE_PROPERTY")}
          </output>
        ) : (
          <p className="truncate text-[11px] text-muted-foreground" title={summary || undefined}>
            {summary || t("SCHEMA_DIRTY_BAR.SCHEMA_PROPERTIES_ARE_USED_ACROSS")}
          </p>
        )}
      </div>
      <div className="flex-1" />
      <Button
        size="sm"
        type={onSave ? "button" : "submit"}
        disabled={!isValid || isEmpty || isSaving}
        aria-describedby={isEmpty ? emptyMessageId : undefined}
        onClick={onSave}
      >
        {t("common:SAVE")}
      </Button>
    </div>
  );
}
