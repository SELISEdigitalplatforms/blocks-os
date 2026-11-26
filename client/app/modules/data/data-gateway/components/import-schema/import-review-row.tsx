import { ChevronDown, TriangleAlert } from "lucide-react";
import { useId, useMemo } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import {
  ImportChangeRow,
  ImportDiffEditor,
  ImportStatusChip,
  ImportValuePair,
} from "@/components/import-review";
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
import {
  changeDiffTexts,
  isDiffChange,
} from "@/modules/data/data-gateway/components/import-schema/change-values";
import { ImportCompareJson } from "@/modules/data/data-gateway/components/import-schema/import-compare-json";
import { ImportReadableValue } from "@/modules/data/data-gateway/components/import-schema/import-readable-value";

const KIND_BADGES = {
  added: { variant: "info", key: "KIND_ADDED" },
  removed: { variant: "error", key: "KIND_REMOVED" },
  changed: { variant: "warning", key: "KIND_CHANGED" },
} as const;

/** Function's per-file diff height. */
const CHANGE_DIFF_HEIGHT = 280;

const KindBadge = ({ kind }: { kind: ISchemaImportChange["kind"] }) => {
  const { t } = useT("data.gateway.schema");
  const badge = KIND_BADGES[kind] ?? KIND_BADGES.changed;
  return (
    <Badge variant={badge.variant} className="w-fit rounded-md px-2 py-0">
      {t(`IMPORT_SCHEMA_MODAL.${badge.key}`)}
    </Badge>
  );
};

/** The diff of one changed value; rendered only while its row is open, so pretty-printing waits until then. */
const ChangeDiff = ({ change, label }: { change: ISchemaImportChange; label: string }) => {
  const { t } = useT("data.gateway.schema");
  const { original, modified, language } = useMemo(
    () => changeDiffTexts(change.mine, change.incoming),
    [change.mine, change.incoming],
  );
  return (
    <ImportDiffEditor
      original={original}
      modified={modified}
      language={language}
      height={CHANGE_DIFF_HEIGHT}
      originalAriaLabel={t("IMPORT_SCHEMA_MODAL.CURRENT_VALUE_OF", { label })}
      modifiedAriaLabel={t("IMPORT_SCHEMA_MODAL.INCOMING_VALUE_OF", { label })}
    />
  );
};

type ChangeItemProps = {
  change: ISchemaImportChange;
  /** Whether the change is shown as a diff (§6.3), worked out once per review by the row. */
  isDiff: boolean;
  openDiff: boolean;
};

const ChangeItem = ({ change, isDiff, openDiff }: ChangeItemProps) => {
  const label = changeLabel(change);
  if (isDiff)
    return (
      <li className="min-w-0" data-testid="import-review-change">
        <ImportChangeRow
          label={label}
          aside={<KindBadge kind={change.kind} />}
          wrapLabel
          defaultOpen={openDiff}
        >
          <ChangeDiff change={change} label={label} />
        </ImportChangeRow>
      </li>
    );
  return (
    <li
      className="flex min-w-0 flex-col gap-1.5 rounded-sm border border-border/40 p-2"
      data-testid="import-review-change"
    >
      <div className="flex flex-wrap items-center gap-2">
        <span className="min-w-0 break-words text-xs font-medium">{label}</span>
        <KindBadge kind={change.kind} />
      </div>
      {change.kind === "changed" ? (
        <ImportValuePair mine={change.mine} incoming={change.incoming} />
      ) : (
        <ImportReadableValue
          field={change.field}
          label={label}
          side={change.kind === "added" ? "incoming" : "mine"}
          value={change.kind === "added" ? change.incoming : change.mine}
        />
      )}
    </li>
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
  // Which changes are diffs, parsed once per review rather than on every render; a row with exactly one diff-type
  // change shows that diff open (D7).
  const diffChanges = useMemo(
    () => new Set(expandable && expanded ? row.changes.filter(isDiffChange) : []),
    [expandable, expanded, row.changes],
  );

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
            <ImportCompareJson row={row} />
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
                    <ChangeItem
                      key={`${change.field}-${change.kind}`}
                      change={change}
                      isDiff={diffChanges.has(change)}
                      openDiff={diffChanges.size === 1}
                    />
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
