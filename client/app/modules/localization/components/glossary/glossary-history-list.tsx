import { ArrowRight, RotateCcw } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import GlossaryStatusBadge from "@/modules/localization/components/glossary/glossary-status-badge";
import type { IGlossaryHistoryEntry } from "@/modules/localization/models/glossary-history";
import {
  canRestoreEntry,
  formatHistoryDate,
  getActionLabel,
  getChangeSummary,
  getStatusChange,
  type GlossaryHistoryLookups,
} from "@/modules/localization/utils/glossary-history";

const LOCALIZATION_GLOSSARY_MODULE = "localization.glossary";

/** Status before → after as badges; screen readers hear "Draft changed to Approved" (H4, C12). */
export const GlossaryHistoryStatusChange = ({
  entry,
}: Readonly<{ entry: Pick<IGlossaryHistoryEntry, "changes"> }>) => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  const statusChange = getStatusChange(entry);
  if (!statusChange?.after) return null;
  return (
    <span className="inline-flex flex-wrap items-center gap-1">
      {statusChange.before && <GlossaryStatusBadge status={statusChange.before} />}
      {statusChange.before && (
        <>
          <ArrowRight className="h-3.5 w-3.5 text-low-emphasis" aria-hidden="true" />
          <span className="sr-only">{t("GLOSSARY_HISTORY.CHANGED_TO")}</span>
        </>
      )}
      <GlossaryStatusBadge status={statusChange.after} />
    </span>
  );
};

/** Up to three changed-field labels, then "+N more" (H2). */
export const GlossaryHistoryChangeSummary = ({
  entry,
  lookups,
}: Readonly<{
  entry: Pick<IGlossaryHistoryEntry, "changes">;
  lookups: GlossaryHistoryLookups;
}>) => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  const { labels, more } = getChangeSummary(t, entry, lookups);
  if (labels.length === 0) return null;
  return (
    <span className="text-sm text-medium-emphasis">
      {labels.join(", ")}
      {more > 0 && ` ${t("GLOSSARY_HISTORY.MORE", { count: more })}`}
    </span>
  );
};

/** The local date and time, with the full ISO time as its title. */
export const GlossaryHistoryDate = ({ value }: Readonly<{ value: string }>) => {
  const date = formatHistoryDate(value);
  return (
    <time dateTime={date.iso} title={date.iso} className="text-sm text-medium-emphasis">
      {`${date.date} ${date.time}`.trim()}
    </time>
  );
};

interface GlossaryHistoryListProps {
  entries: IGlossaryHistoryEntry[];
  lookups: GlossaryHistoryLookups;
  /** The term's current version: its entry shows "Current version" and no Restore button (C2). */
  currentVersion: number | undefined;
  /** The entry that shows "Current version", if it is on this page. */
  currentEntryId: string | undefined;
  canManage: boolean;
  isRestoring: boolean;
  onViewChanges: (entry: IGlossaryHistoryEntry) => void;
  onRestore: (entry: IGlossaryHistoryEntry) => void;
}

/**
 * The rows of a term's history, newest first (SPEC41 H2). A single line from `md` up with the buttons on the right;
 * stacked below it, with full-width buttons (C13).
 */
const GlossaryHistoryList = ({
  entries,
  lookups,
  currentVersion,
  currentEntryId,
  canManage,
  isRestoring,
  onViewChanges,
  onRestore,
}: Readonly<GlossaryHistoryListProps>) => {
  const { t } = useT(LOCALIZATION_GLOSSARY_MODULE);
  return (
    <ul className="flex flex-col" aria-label={t("GLOSSARY_HISTORY.LIST_ARIA")}>
      {entries.map((entry) => {
        const isCurrent = entry.itemId === currentEntryId;
        const showRestore = !isCurrent && canRestoreEntry(entry, currentVersion, canManage);
        return (
          <li
            key={entry.itemId}
            className="flex flex-col gap-3 border-b py-3 last:border-b-0 md:flex-row md:items-center md:justify-between md:gap-4"
          >
            <div className="flex min-w-0 flex-col gap-1">
              <div className="flex flex-wrap items-baseline gap-x-2">
                <span className="text-sm font-medium text-high-emphasis">{entry.userName}</span>
                <GlossaryHistoryDate value={entry.createDate} />
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <span className="text-sm text-high-emphasis">
                  {getActionLabel(t, entry, lookups)}
                </span>
                <GlossaryHistoryStatusChange entry={entry} />
                <GlossaryHistoryChangeSummary entry={entry} lookups={lookups} />
              </div>
            </div>
            <div className="flex flex-col gap-2 md:shrink-0 md:flex-row md:items-center">
              {isCurrent && (
                <span className="text-sm font-medium text-medium-emphasis md:px-2">
                  {t("GLOSSARY_HISTORY.CURRENT_VERSION")}
                </span>
              )}
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="w-full md:w-auto"
                onClick={() => onViewChanges(entry)}
              >
                {t("GLOSSARY_HISTORY.VIEW_CHANGES")}
              </Button>
              {showRestore && (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  className="w-full gap-2 md:w-auto"
                  onClick={() => onRestore(entry)}
                  disabled={isRestoring}
                >
                  <RotateCcw className="h-4 w-4" aria-hidden="true" />
                  {t("GLOSSARY_HISTORY.RESTORE")}
                </Button>
              )}
            </div>
          </li>
        );
      })}
    </ul>
  );
};

export default GlossaryHistoryList;
