import type { TFunction } from "@seliseblocks/genesis-os/i18n";
import {
  GLOSSARY_PART_OF_SPEECH_LABELS,
  GLOSSARY_STATUSES,
  type GlossaryPartOfSpeech,
  type GlossaryStatus,
  type IModuleGets,
  type ILanguageConfig,
} from "@/modules/localization/models/language";
import type {
  IGlossaryHistoryEntry,
  GlossaryHistoryAction,
  GlossaryHistorySource,
} from "@/modules/localization/models/glossary-history";
import { formatUiDate, type UiDateFormat } from "@/lib/ui-locale";

/** Changed-field labels shown in a row before "+N more" (SPEC41 H2). */
export const HISTORY_SUMMARY_FIELDS = 3;

/** SPEC40 6.3 field ids that are not per language, mapped to their `GLOSSARY_HISTORY.FIELD.*` label. */
const FIELD_LABEL_KEYS: Record<string, string> = {
  name: "GLOSSARY_HISTORY.FIELD.NAME",
  rule: "GLOSSARY_HISTORY.FIELD.RULE",
  status: "GLOSSARY_HISTORY.FIELD.STATUS",
  caseSensitive: "GLOSSARY_HISTORY.FIELD.CASE_SENSITIVE",
  variants: "GLOSSARY_HISTORY.FIELD.VARIANTS",
  definition: "GLOSSARY_HISTORY.FIELD.DEFINITION",
  internalNote: "GLOSSARY_HISTORY.FIELD.INTERNAL_NOTE",
  partOfSpeech: "GLOSSARY_HISTORY.FIELD.PART_OF_SPEECH",
  usageExamples: "GLOSSARY_HISTORY.FIELD.USAGE_EXAMPLES",
  type: "GLOSSARY_HISTORY.FIELD.TYPE",
  language: "GLOSSARY_HISTORY.FIELD.LANGUAGE",
  scope: "GLOSSARY_HISTORY.FIELD.SCOPE",
  modules: "GLOSSARY_HISTORY.FIELD.MODULES",
};

const TRANSLATION_FIELD = /^translations\.(.+)\.(value|forbiddenValues)$/;

const SOURCE_LABEL_KEYS: Record<GlossaryHistorySource, string> = {
  save: "GLOSSARY_HISTORY.SOURCE.SAVE",
  import: "GLOSSARY_HISTORY.SOURCE.IMPORT",
  restore: "GLOSSARY_HISTORY.SOURCE.RESTORE",
  delete: "GLOSSARY_HISTORY.SOURCE.DELETE",
  moduleTagging: "GLOSSARY_HISTORY.SOURCE.MODULE_TAGGING",
  moduleDeleted: "GLOSSARY_HISTORY.SOURCE.MODULE_DELETED",
};

export const ACTION_LABEL_KEYS: Record<GlossaryHistoryAction, string> = {
  created: "GLOSSARY_HISTORY.ACTION.CREATED",
  updated: "GLOSSARY_HISTORY.ACTION.UPDATED",
  restored: "GLOSSARY_HISTORY.ACTION.RESTORED",
  deleted: "GLOSSARY_HISTORY.ACTION.DELETED",
  moduleAdded: "GLOSSARY_HISTORY.ACTION.MODULE_ADDED",
  moduleRemoved: "GLOSSARY_HISTORY.ACTION.MODULE_REMOVED",
};

/** The project lists the history labels need; the caller passes the ones it already loaded. */
export interface GlossaryHistoryLookups {
  languages: ILanguageConfig[] | undefined;
  modules: IModuleGets[] | undefined;
}

const languageName = (code: string, lookups: GlossaryHistoryLookups) =>
  lookups.languages?.find((language) => language.languageCode.toLowerCase() === code.toLowerCase())
    ?.languageName ?? code;

/** A module's name, or its id when the module is gone (C9). */
export const moduleName = (id: string, lookups: GlossaryHistoryLookups) =>
  lookups.modules?.find((module) => module.itemId === id)?.moduleName ?? id;

/** "German translation", "German forbidden words", "Status"…; an unknown culture shows its code (C9). */
export const getFieldLabel = (t: TFunction, field: string, lookups: GlossaryHistoryLookups) => {
  const translation = TRANSLATION_FIELD.exec(field);
  if (translation) {
    const language = languageName(translation[1], lookups);
    return translation[2] === "value"
      ? t("GLOSSARY_HISTORY.FIELD.TRANSLATION", { language })
      : t("GLOSSARY_HISTORY.FIELD.FORBIDDEN_VALUES", { language });
  }
  const key = FIELD_LABEL_KEYS[field];
  return key ? t(key) : field;
};

/** "Edited", "Added to module Checkout"; an import adds "(import)" (H14). */
export const getActionLabel = (
  t: TFunction,
  entry: Pick<IGlossaryHistoryEntry, "action" | "source" | "moduleId">,
  lookups: GlossaryHistoryLookups,
) => {
  const key = ACTION_LABEL_KEYS[entry.action];
  const module = entry.moduleId ? moduleName(entry.moduleId, lookups) : "";
  const label = key ? t(key, { module }) : entry.action;
  return entry.source === "import"
    ? t("GLOSSARY_HISTORY.ACTION.WITH_IMPORT", { action: label })
    : label;
};

export const getSourceLabel = (t: TFunction, source: GlossaryHistorySource) => {
  const key = SOURCE_LABEL_KEYS[source];
  return key ? t(key) : source;
};

/** The first changed-field labels and how many more there are (H2). */
export const getChangeSummary = (
  t: TFunction,
  entry: Pick<IGlossaryHistoryEntry, "changes">,
  lookups: GlossaryHistoryLookups,
) => {
  const labels = (entry.changes ?? []).map((change) => getFieldLabel(t, change.field, lookups));
  return {
    labels: labels.slice(0, HISTORY_SUMMARY_FIELDS),
    more: Math.max(0, labels.length - HISTORY_SUMMARY_FIELDS),
  };
};

export const isGlossaryStatus = (value: string | undefined): value is GlossaryStatus =>
  !!value && GLOSSARY_STATUSES.includes(value as GlossaryStatus);

/** A stored value as people read it: module names, language names, Yes / No, part-of-speech labels. */
export const getValueLabel = (
  t: TFunction,
  field: string,
  value: string,
  lookups: GlossaryHistoryLookups,
) => {
  switch (field) {
    case "modules":
      return moduleName(value, lookups);
    case "language":
      return languageName(value, lookups);
    case "caseSensitive":
      return value === "true" ? t("GLOSSARY_HISTORY.VALUE.YES") : t("GLOSSARY_HISTORY.VALUE.NO");
    case "scope":
      return value === "true"
        ? t("GLOSSARY_HISTORY.VALUE.WHOLE_PROJECT")
        : t("GLOSSARY_HISTORY.VALUE.SELECTED_MODULES");
    case "partOfSpeech":
      return GLOSSARY_PART_OF_SPEECH_LABELS[value as GlossaryPartOfSpeech] ?? value;
    default:
      return value;
  }
};

/** The status before and after, when the entry changed it (H4). */
export const getStatusChange = (entry: Pick<IGlossaryHistoryEntry, "changes">) => {
  const change = entry.changes?.find((item) => item.field === "status");
  if (!change) return null;
  const before = change.before[0];
  const after = change.after[0];
  return {
    before: isGlossaryStatus(before) ? before : null,
    after: isGlossaryStatus(after) ? after : null,
  };
};

/** English keeps "Dec 12, 2026" (US order); other languages use their own locale with the same fields. */
const HISTORY_DATE: UiDateFormat = {
  englishLocale: "en-US",
  intl: { year: "numeric", month: "short", day: "numeric" },
};
/** English keeps "09:41 AM"; other languages use their own locale with the same fields. */
const HISTORY_TIME: UiDateFormat = {
  englishLocale: "en-US",
  intl: { hour: "2-digit", minute: "2-digit" },
};

/** Same format as the key timeline (`timeline.tsx` callers): "Dec 12, 2026" and "09:41 AM", local time. */
export const formatHistoryDate = (iso: string) => {
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return { date: iso, time: "", iso };
  return {
    date: formatUiDate(date, HISTORY_DATE),
    time: formatUiDate(date, HISTORY_TIME),
    iso: date.toISOString(),
  };
};

/**
 * Whether the term page offers "Restore this version" on an entry (C1, C2): a manager, an entry the server marks
 * restorable (not a delete, the term still exists), and a version other than the term's current one.
 */
export const canRestoreEntry = (
  entry: Pick<IGlossaryHistoryEntry, "action" | "isRestorable" | "versionAfter">,
  currentVersion: number | undefined,
  canManage: boolean,
) =>
  canManage &&
  entry.isRestorable &&
  entry.action !== "deleted" &&
  entry.versionAfter !== null &&
  entry.versionAfter !== currentVersion;

/** The newest entry on the page whose version is the term's current one: it shows "Current version" (C2). */
export const getCurrentVersionEntryId = (
  entries: Pick<IGlossaryHistoryEntry, "itemId" | "action" | "versionAfter">[],
  currentVersion: number | undefined,
) =>
  currentVersion === undefined
    ? undefined
    : entries.find((entry) => entry.action !== "deleted" && entry.versionAfter === currentVersion)
        ?.itemId;
