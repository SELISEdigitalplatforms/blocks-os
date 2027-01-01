import { useLayoutEffect, useRef } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Badge } from "@/components/ui-kits/badge/badge";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui-kits/table/table";
import { getTextDirection } from "@/lib/text-direction";
import GlossaryRuleBadge from "@/modules/localization/components/glossary/glossary-rule-badge";
import GlossaryStatusBadge from "@/modules/localization/components/glossary/glossary-status-badge";
import { GLOSSARY_RULES, type GlossaryRule } from "@/modules/localization/models/glossary-meta";
import type { IGlossaryHistoryEntry } from "@/modules/localization/models/glossary-history";
import {
  formatHistoryDate,
  getActionLabel,
  getFieldLabel,
  getValueLabel,
  isGlossaryStatus,
  type GlossaryHistoryLookups,
} from "@/modules/localization/utils/glossary-history";

const LOCALIZATION_GLOSSARY_MODULE = "localization.glossary";

/** Fields whose values are a list: shown as chips, like the translation chips of the glossary table. */
const LIST_FIELDS = new Set(["variants", "usageExamples", "modules"]);
const isListField = (field: string) => LIST_FIELDS.has(field) || field.endsWith(".forbiddenValues");

const TRANSLATION_VALUE = /^translations\.(.+)\.value$/;

const isGlossaryRule = (value: string): value is GlossaryRule =>
  GLOSSARY_RULES.includes(value as GlossaryRule);

const EmptyValue = () => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  return (
    <span className="text-low-emphasis">
      <span aria-hidden="true">—</span>
      <span className="sr-only">{t("GLOSSARY_HISTORY.EMPTY_VALUE")}</span>
    </span>
  );
};

interface ChangeValueProps {
  field: string;
  values: string[];
  lookups: GlossaryHistoryLookups;
}

const ChangeValue = ({ field, values, lookups }: Readonly<ChangeValueProps>) => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  if (values.length === 0) return <EmptyValue />;

  const [first] = values;
  if (field === "status" && isGlossaryStatus(first)) return <GlossaryStatusBadge status={first} />;
  if (field === "rule" && isGlossaryRule(first)) return <GlossaryRuleBadge rule={first} />;

  if (isListField(field)) {
    return (
      <div className="flex flex-wrap gap-1">
        {values.map((value, index) => (
          // Values may repeat (usage examples), so the index keeps keys unique.
          <Badge
            key={`${index}-${value}`}
            variant="outline"
            className="whitespace-normal break-words font-medium"
          >
            {getValueLabel(t, field, value, lookups)}
          </Badge>
        ))}
      </div>
    );
  }

  const culture = TRANSLATION_VALUE.exec(field)?.[1];
  return (
    <span
      className="whitespace-pre-wrap break-words text-high-emphasis"
      dir={culture ? getTextDirection(culture) : undefined}
    >
      {getValueLabel(t, field, first, lookups)}
    </span>
  );
};

interface GlossaryHistoryChangesDialogProps {
  /** The entry to show; `null` closes the dialog. */
  entry: IGlossaryHistoryEntry | null;
  lookups: GlossaryHistoryLookups;
  onClose: () => void;
}

/**
 * One history entry, field by field: label, before and after (SPEC41 H3). Same dialog and table as the key
 * timeline's difference dialog. Radix traps focus and returns it to the "View changes" button on close (C12).
 */
const GlossaryHistoryChangesDialog = ({
  entry,
  lookups,
  onClose,
}: Readonly<GlossaryHistoryChangesDialogProps>) => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  const date = entry ? formatHistoryDate(entry.createDate) : null;
  // The dialog opens from a plain button, not a Radix trigger, so it remembers what had focus (the "View changes"
  // button) before the dialog moves focus inside, and returns focus there on close (C12).
  const returnFocusRef = useRef<HTMLElement | null>(null);
  useLayoutEffect(() => {
    if (entry) returnFocusRef.current = document.activeElement as HTMLElement | null;
  }, [entry]);

  return (
    <Dialog open={!!entry} onOpenChange={(open) => !open && onClose()}>
      <DialogContent
        className="max-h-[85vh] max-w-3xl overflow-y-auto"
        onCloseAutoFocus={(event) => {
          const target = returnFocusRef.current;
          if (target?.isConnected) {
            event.preventDefault();
            target.focus();
          }
        }}
      >
        <DialogHeader>
          <DialogTitle>{entry?.glossaryName || t("GLOSSARY_HISTORY.CHANGES_TITLE")}</DialogTitle>
          {entry && date && (
            <DialogDescription className="text-sm text-medium-emphasis wrap-anywhere">
              {t("GLOSSARY_HISTORY.CHANGES_DESCRIPTION", {
                action: getActionLabel(t, entry, lookups),
                name: entry.userName,
                date: `${date.date} ${date.time}`.trim(),
              })}
            </DialogDescription>
          )}
        </DialogHeader>

        {entry &&
          (entry.changes.length === 0 ? (
            <p className="py-4 text-sm text-medium-emphasis">
              {t("GLOSSARY_HISTORY.NO_FIELD_CHANGES")}
            </p>
          ) : (
            <div className="w-full overflow-x-auto">
              <Table className="text-sm">
                <TableHeader>
                  <TableRow className="hover:bg-transparent">
                    <TableHead className="font-bold text-medium-emphasis">
                      {t("GLOSSARY_HISTORY.COLUMN_FIELD")}
                    </TableHead>
                    <TableHead className="font-bold text-medium-emphasis">
                      {t("GLOSSARY_HISTORY.COLUMN_BEFORE")}
                    </TableHead>
                    <TableHead className="font-bold text-medium-emphasis">
                      {t("GLOSSARY_HISTORY.COLUMN_AFTER")}
                    </TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {entry.changes.map((change) => (
                    <TableRow key={change.field} className="align-top">
                      <TableCell className="font-medium text-high-emphasis">
                        {getFieldLabel(t, change.field, lookups)}
                      </TableCell>
                      <TableCell>
                        <ChangeValue
                          field={change.field}
                          values={change.before}
                          lookups={lookups}
                        />
                      </TableCell>
                      <TableCell>
                        <ChangeValue field={change.field} values={change.after} lookups={lookups} />
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </div>
          ))}
      </DialogContent>
    </Dialog>
  );
};

export default GlossaryHistoryChangesDialog;
