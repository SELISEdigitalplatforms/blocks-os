import React, { useLayoutEffect, useRef } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { AlertTriangle } from "lucide-react";
import {
  FilterChangeHandler,
  FilterToolbar,
  useSortQueryParams,
} from "@/modules/localization/components/shared/filter-toolbar";
import {
  createParser,
  parseAsArrayOf,
  parseAsBoolean,
  parseAsInteger,
  parseAsString,
  useQueryStates,
} from "nuqs";
import {
  DEFAULT_KEY_PAGE_SIZE,
  parseKeyPageSize,
  type KeyPageSize,
} from "@/modules/localization/pages/language-table/language-table.utils";

const parseAsKeyPageSize = createParser<KeyPageSize>({
  parse: parseKeyPageSize,
  serialize: String,
});

export const useKeysFilterQueryParams = () => {
  const [queryParams, setQueryParams] = useQueryStates({
    pageNumber: parseAsInteger.withDefault(0),
    pageSize: parseAsKeyPageSize.withDefault(DEFAULT_KEY_PAGE_SIZE),
    search: parseAsString.withDefault(""),
    moduleIds: parseAsArrayOf(parseAsString).withDefault([]),
    missingLanguages: parseAsArrayOf(parseAsString).withDefault([]),
    createStartDate: parseAsString.withDefault(""),
    createEndDate: parseAsString.withDefault(""),
    lastUpdateStartDate: parseAsString.withDefault(""),
    lastUpdateEndDate: parseAsString.withDefault(""),
    resourceSearch: parseAsString.withDefault(""),
    duplicates: parseAsBoolean.withDefault(false),
    glossaryIssues: parseAsBoolean.withDefault(false),
  });
  return { queryParams, setQueryParams };
};
/**
 * The Glossary issues chip is shown only when it can narrow the keys (a count above 0 under the
 * other filters) or when it is already on, so an active filter is never hidden (SPEC18). An unknown
 * (loading, failed, no tenant), non-finite or negative count counts as 0.
 */
export const shouldShowGlossaryIssuesFilter = (isOn: boolean, count: number | undefined) =>
  isOn || (typeof count === "number" && Number.isFinite(count) && count > 0);

/**
 * Where focus goes when the chip the user just turned off disappears: the sheet's "Show results"
 * button inside the mobile filter sheet, otherwise the Modules filter (the first control of the row).
 */
const findFocusTargetAfterChipHides = (
  chip: Element | null,
  fieldset: HTMLFieldSetElement | null,
  showResultsLabel: string,
): HTMLElement | null => {
  const dialog = chip?.closest('[role="dialog"]');
  if (dialog) {
    const buttons = Array.from(dialog.querySelectorAll<HTMLButtonElement>("button"));
    return buttons.find((button) => button.textContent?.trim() === showResultsLabel) ?? null;
  }
  const row = chip && fieldset?.contains(chip) ? chip.parentElement : null;
  const candidates = Array.from(
    (row ?? fieldset)?.querySelectorAll<HTMLButtonElement>("button") ?? [],
  );
  return candidates.find((button) => button.offsetParent !== null) ?? candidates[0] ?? null;
};

export const useKeysSortQueryParams = () =>
  useSortQueryParams({ initial: { property: "KeyName", isDescending: false } });

export function LanguageTableToolbar({
  languageModulesData,
  languagesData,
  glossaryIssueCount,
  disabled = false,
}: Readonly<{
  languageModulesData: Array<{ itemId: string; moduleName: string }>;
  languagesData: Array<{ languageCode: string; languageName: string }>;
  glossaryIssueCount?: number;
  disabled?: boolean;
}>) {
  const { t } = useT("localization.language-table");
  const { t: tShared } = useT("localization.shared");
  const { queryParams, setQueryParams } = useKeysFilterQueryParams();
  const showGlossaryIssuesFilter = shouldShowGlossaryIssuesFilter(
    queryParams.glossaryIssues,
    glossaryIssueCount,
  );
  const fieldsetRef = useRef<HTMLFieldSetElement>(null);
  // Set when the user turns the chip off and it is about to disappear; consumed once it has.
  const focusAfterChipHidesRef = useRef<HTMLElement | null>(null);

  useLayoutEffect(() => {
    if (showGlossaryIssuesFilter) return;
    const target = focusAfterChipHidesRef.current;
    focusAfterChipHidesRef.current = null;
    target?.focus();
  }, [showGlossaryIssuesFilter]);
  const onChange: FilterChangeHandler<{
    search: string;
    moduleIds: string[];
    missingLanguages: string[];
    createDate: { from?: Date; to?: Date } | null;
    lastUpdateDate: { from?: Date; to?: Date } | null;
    glossaryIssues: boolean;
  }> = (key, value) => {
    if (key === "glossaryIssues" && value === false) {
      // Turning the filter off hides the chip unless the count is above 0; keep focus off <body>.
      focusAfterChipHidesRef.current = shouldShowGlossaryIssuesFilter(false, glossaryIssueCount)
        ? null
        : findFocusTargetAfterChipHides(
            document.activeElement,
            fieldsetRef.current,
            tShared("FILTER_TOOLBAR.SHOW_RESULTS"),
          );
    }
    if (key === "createDate") {
      const dateValue = value as { from?: Date; to?: Date } | null;
      const from = dateValue?.from;
      const to = dateValue?.to;

      setQueryParams((prev) => ({
        ...prev,
        createStartDate: from?.toISOString() || "",
        createEndDate: to?.toISOString() || "",
        pageNumber: 0,
      }));
      return;
    }
    if (key === "lastUpdateDate") {
      const dateValue = value as { from?: Date; to?: Date } | null;
      const from = dateValue?.from;
      const to = dateValue?.to;

      setQueryParams((prev) => ({
        ...prev,
        lastUpdateStartDate: from?.toISOString() || "",
        lastUpdateEndDate: to?.toISOString() || "",
        pageNumber: 0,
      }));
      return;
    }
    setQueryParams((prev) => ({
      ...prev,
      [key]: value,
      pageNumber: 0,
    }));
  };
  const onReset = () => {
    setQueryParams(null);
  };
  return (
    <fieldset
      ref={fieldsetRef}
      disabled={disabled}
      className="m-0 flex min-w-0 flex-col gap-3 border-0 p-0 md:flex-row md:flex-wrap md:items-center md:gap-4"
    >
      <div className="min-w-0 md:contents">
        <FilterToolbar
          filters={[
            // { key: "search", type: "SearchInput", label: "label" },
            {
              key: "moduleIds",
              type: "MultiSelect",
              label: t("LANGUAGE_TABLE_TOOLBAR.MODULES"),
              props: {
                options: languageModulesData?.map((module) => ({
                  label: module.moduleName,
                  value: module.itemId,
                })),
              },
            },
            {
              key: "missingLanguages",
              type: "MultiSelect",
              label: t("LANGUAGE_TABLE_TOOLBAR.MISSING_TRANSLATIONS"),
              props: {
                options: languagesData?.map((lang) => ({
                  label: lang.languageName,
                  value: lang.languageCode,
                })),
              },
            },
            {
              key: "createDate",
              type: "DateRange",
              label: t("LANGUAGE_TABLE_TOOLBAR.CREATE_DATE"),
              props: {
                disableFutureDates: true,
              },
            },
            {
              key: "lastUpdateDate",
              type: "DateRange",
              label: t("LANGUAGE_TABLE_TOOLBAR.LAST_UPDATE_DATE"),
              props: {
                disableFutureDates: true,
              },
            },
            // Left out (not hidden with CSS) when it can't narrow the keys; see shouldShowGlossaryIssuesFilter.
            ...(showGlossaryIssuesFilter
              ? [
                  {
                    key: "glossaryIssues" as const,
                    type: "Toggle" as const,
                    label: t("LANGUAGE_TABLE_TOOLBAR.GLOSSARY_ISSUES"),
                    props: {
                      icon: AlertTriangle,
                      count: glossaryIssueCount,
                      countVariant: "warning" as const,
                    },
                  },
                ]
              : []),
          ]}
          values={{
            search: queryParams.search,
            moduleIds: queryParams.moduleIds,
            missingLanguages: queryParams.missingLanguages,
            createDate: {
              from: queryParams.createStartDate ? new Date(queryParams.createStartDate) : undefined,
              to: queryParams.createEndDate ? new Date(queryParams.createEndDate) : undefined,
            },
            lastUpdateDate: {
              from: queryParams.lastUpdateStartDate
                ? new Date(queryParams.lastUpdateStartDate)
                : undefined,
              to: queryParams.lastUpdateEndDate
                ? new Date(queryParams.lastUpdateEndDate)
                : undefined,
            },
            resourceSearch: queryParams.resourceSearch,
            glossaryIssues: queryParams.glossaryIssues,
          }}
          defaultValues={{
            search: "",
            moduleIds: [],
            missingLanguages: [],
            createDate: { from: undefined, to: undefined },
            lastUpdateDate: { from: undefined, to: undefined },
            resourceSearch: "",
            glossaryIssues: false,
          }}
          onChange={onChange}
          onReset={onReset}
          disabled={disabled}
        />
      </div>
    </fieldset>
  );
}
