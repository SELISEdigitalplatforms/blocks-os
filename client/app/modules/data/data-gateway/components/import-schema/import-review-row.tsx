import { ChevronDown, TriangleAlert } from "lucide-react";
import { useId } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { ImportStatusChip, ImportValuePair } from "@/components/import-review";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";
import { Badge } from "@/components/ui-kits/badge/badge";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  Collapsible,
  CollapsibleContent,
  CollapsibleTrigger,
} from "@/components/ui-kits/collapsible/collapsible";
import { cn } from "@/lib/utils";
import type {
  ISchemaImportChange,
  ISchemaImportPreviewRow,
} from "@/modules/data/data-gateway/models/schema-import-export-notification";
import { blockedReasonText } from "@/modules/data/data-gateway/components/import-schema/blocked-reason";
import {
  changeGroupTitle,
  changeLabel,
  groupChanges,
} from "@/modules/data/data-gateway/components/import-schema/change-labels";

const KIND_BADGES = {
  added: { variant: "info", key: "KIND_ADDED" },
  removed: { variant: "error", key: "KIND_REMOVED" },
  changed: { variant: "warning", key: "KIND_CHANGED" },
} as const;

const ChangeItem = ({ change }: { change: ISchemaImportChange }) => {
  const { t } = useT("data.gateway.schema");
  const badge = KIND_BADGES[change.kind] ?? KIND_BADGES.changed;
  return (
    <li
      className="flex min-w-0 flex-col gap-1.5 rounded-sm border border-border/40 p-2"
      data-testid="import-review-change"
    >
      <div className="flex flex-wrap items-center gap-2">
        <span className="min-w-0 break-words text-xs font-medium">{changeLabel(change)}</span>
        <Badge variant={badge.variant} className="w-fit rounded-md px-2 py-0">
          {t(`IMPORT_SCHEMA_MODAL.${badge.key}`)}
        </Badge>
      </div>
      {change.kind === "changed" ? (
        <ImportValuePair mine={change.mine} incoming={change.incoming} />
      ) : (
        <SingleValue
          side={change.kind === "added" ? "incoming" : "mine"}
          value={change.kind === "added" ? change.incoming : change.mine}
        />
      )}
    </li>
  );
};

/** Added shows only the incoming value, removed only the current one, with ImportValuePair's titles and style. */
const SingleValue = ({ side, value }: { side: "mine" | "incoming"; value: string | null }) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  return (
    <div className="min-w-0 text-xs">
      <p className="mb-1 font-medium text-medium-emphasis">
        {side === "mine"
          ? t("IMPORT_VALUE_PAIR.MINE_HERE_NOW")
          : t("IMPORT_VALUE_PAIR.INCOMING_FILE")}
      </p>
      {value === null ? (
        <span className="italic text-muted-foreground">{t("IMPORT_VALUE_PAIR.NOT_SET")}</span>
      ) : (
        <pre className="max-h-40 overflow-auto whitespace-pre-wrap break-all font-mono">
          {value}
        </pre>
      )}
    </div>
  );
};

const STATUS_LABEL_KEYS = {
  new: undefined,
  same: "STATUS_UNCHANGED",
  changed: undefined,
  blocked: undefined,
} as const;

type Props = {
  row: ISchemaImportPreviewRow;
  checked: boolean;
  expanded: boolean;
  disabled?: boolean;
  onCheckedChange: (checked: boolean) => void;
  onExpandedChange: (expanded: boolean) => void;
};

/** One schema of the review: checkbox, name, status, why it is blocked, what it requires, warnings and its changes. */
export const ImportReviewRow = ({
  row,
  checked,
  expanded,
  disabled,
  onCheckedChange,
  onExpandedChange,
}: Props) => {
  const { t } = useT("data.gateway.schema");
  const checkboxId = useId();
  const blocked = row.status === "blocked";
  const expandable = row.status === "changed" && row.changes.length > 0;
  const statusKey = STATUS_LABEL_KEYS[row.status];

  return (
    <li
      className="rounded-sm border border-border/40"
      data-testid="import-review-row"
      data-schema={row.schemaName}
    >
      <Collapsible open={expandable && expanded} onOpenChange={onExpandedChange}>
        <div className="flex items-start gap-2.5 p-2.5">
          <Checkbox
            id={checkboxId}
            className="mt-0.5 shrink-0"
            checked={checked}
            disabled={blocked || disabled}
            onCheckedChange={(value) => onCheckedChange(value === true)}
          />
          <div className="flex min-w-0 flex-1 flex-col gap-1">
            <div className="flex flex-wrap items-center gap-2">
              <label htmlFor={checkboxId} className="min-w-0 break-words text-sm font-medium">
                {row.schemaName}
              </label>
              <ImportStatusChip
                status={row.status}
                label={statusKey ? t(`IMPORT_SCHEMA_MODAL.${statusKey}`) : undefined}
              />
            </div>
            {blocked && (
              <div className="text-xs text-error">
                <p>{blockedReasonText(row.reasonCode)}</p>
                {row.reasons.length > 0 && (
                  <ul className="mt-0.5 list-disc space-y-0.5 pl-4">
                    {row.reasons.map((reason, index) => (
                      <li key={`${index}:${reason}`} className="break-words">
                        {reason}
                      </li>
                    ))}
                  </ul>
                )}
              </div>
            )}
            {row.requires.length > 0 && (
              <p className="break-words text-xs text-medium-emphasis">
                {t("IMPORT_SCHEMA_MODAL.REQUIRES", { names: row.requires.join(", ") })}
              </p>
            )}
            {row.warnings.length > 0 && (
              <ul className="flex flex-col gap-1">
                {row.warnings.map((warning) => (
                  <li
                    key={`${warning.code}-${warning.index}`}
                    className="flex items-start gap-1.5 rounded-sm border border-warning-500/50 bg-warning-100 px-2 py-1 text-xs text-warning-800"
                  >
                    <TriangleAlert className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
                    <span className="break-words">
                      {warning.code === "duplicates"
                        ? t("IMPORT_SCHEMA_MODAL.WARNING_DUPLICATES", { name: warning.index })
                        : t("IMPORT_SCHEMA_MODAL.WARNING_COULD_NOT_CHECK", { name: warning.index })}
                    </span>
                  </li>
                ))}
              </ul>
            )}
          </div>
          {expandable && (
            <CollapsibleTrigger
              className="flex shrink-0 items-center gap-1 rounded-sm px-1.5 py-0.5 text-xs text-medium-emphasis hover:text-high-emphasis focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
              aria-label={t(
                expanded
                  ? "IMPORT_SCHEMA_MODAL.HIDE_CHANGES_FOR"
                  : "IMPORT_SCHEMA_MODAL.SHOW_CHANGES_FOR",
                {
                  name: row.schemaName,
                },
              )}
            >
              {t("IMPORT_SCHEMA_MODAL.CHANGES_COUNT", { count: row.changes.length })}
              <ChevronDown
                aria-hidden="true"
                className={cn("h-4 w-4 transition-transform", !expanded && "-rotate-90")}
              />
            </CollapsibleTrigger>
          )}
        </div>
        {/* Collapsed rows render no change list (performance budget). */}
        {expandable && expanded && (
          <CollapsibleContent className="flex flex-col gap-3 border-t border-border/40 p-2.5">
            {groupChanges(row.changes).map(({ group, changes }) => (
              <section
                key={group}
                className="flex min-w-0 flex-col gap-1.5"
                data-testid={`import-review-group-${group}`}
              >
                <h4 className="text-xs font-semibold text-medium-emphasis">
                  {changeGroupTitle(group)}
                </h4>
                <ul className="flex flex-col gap-1.5">
                  {changes.map((change) => (
                    <ChangeItem key={`${change.field}-${change.kind}`} change={change} />
                  ))}
                </ul>
              </section>
            ))}
          </CollapsibleContent>
        )}
      </Collapsible>
    </li>
  );
};
