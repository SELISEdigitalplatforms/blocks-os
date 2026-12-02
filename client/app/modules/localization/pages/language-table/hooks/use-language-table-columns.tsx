import { memo, useMemo } from "react";
import type { ColumnDef, Row } from "@tanstack/react-table";
import { ChevronRight } from "lucide-react";
import { Badge, type BadgeProps } from "@/components/ui-kits/badge/badge";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { CopyableTableValue } from "@/modules/localization/components/shared/copyable-table-value/copyable-table-value";
import { FilterControls, type SortValue } from "@/modules/localization/components/shared/filter-toolbar";
import { GlossaryIssueBadge } from "../components/glossary-issue-badge";
import { cn } from "@/lib/utils";
import { getTextDirection } from "@/lib/text-direction";
import {
  MODULE_BADGE_BASE_CLASS,
  buildModuleBadgeColorMap,
  getModuleBadgeColorClass,
} from "@/modules/localization/utils/module-badge";
import type {
  IBlocksLanguageKey,
  ILanguageConfig,
  IModuleGets,
} from "@/modules/localization/models/language";
import { useT, type TFunction } from "@seliseblocks/genesis-os/i18n";

const LOCALIZATION_LANGUAGE_TABLE_MODULE = "localization.language-table";

const COMPLETENESS_BADGE_VARIANT: Record<
  string,
  { variant: BadgeProps["variant"]; className?: string }
> = {
  Complete: { variant: "success" },
  Partial: { variant: "warning" },
};

const CompletenessBadge = ({ value }: { value: string }) => {
  const { t } = useT(LOCALIZATION_LANGUAGE_TABLE_MODULE);
  const labels: Record<string, string> = {
    Complete: t("USE_LANGUAGE_TABLE_COLUMNS.COMPLETE"),
    Partial: t("USE_LANGUAGE_TABLE_COLUMNS.PARTIAL"),
    "No translation": t("USE_LANGUAGE_TABLE_COLUMNS.NO_TRANSLATION"),
  };
  const { variant, className } = COMPLETENESS_BADGE_VARIANT[value] ?? {
    variant: "outline",
    className: "border-transparent bg-muted text-muted-foreground",
  };
  return (
    <Badge variant={variant} className={`rounded-full ${className ?? ""}`}>
      {labels[value] ?? value}
    </Badge>
  );
};

const KeyNameCell = memo(({ keyName }: { keyName: string | null | undefined }) => {
  const { t } = useT(LOCALIZATION_LANGUAGE_TABLE_MODULE);
  const characterWidth = 7.5;
  const horizontalPadding = 8;
  const containerWidth = 150;
  const displayValue = keyName ?? t("USE_LANGUAGE_TABLE_COLUMNS.UNNAMED_KEY");
  const shouldShowFullValue =
    displayValue.length * characterWidth + horizontalPadding > containerWidth;

  return (
    <CopyableTableValue
      value={keyName}
      displayValue={displayValue}
      label={t("USE_LANGUAGE_TABLE_COLUMNS.KEY_LABEL")}
      className="ml-2 w-full sm:ml-0"
      valueClassName="max-w-full truncate text-primary"
      valueTooltip={shouldShowFullValue ? displayValue : undefined}
    />
  );
});
KeyNameCell.displayName = "KeyNameCell";

const DateCell = ({ value }: { value: string | null | undefined }) => (
  <div className="ml-2 sm:ml-0 sm:w-[150px]">
    {value ? new Date(value).toLocaleDateString() : "—"}
  </div>
);

export const hasNonEmptyValue = (
  resource: IBlocksLanguageKey["resources"][number] | undefined,
): boolean =>
  resource?.value !== null && resource?.value !== undefined && resource.value.trim() !== "";

export const isKeyComplete = (
  resources: IBlocksLanguageKey["resources"],
  languageCodes: string[],
): boolean =>
  languageCodes.every((languageCode) => {
    const resource = resources.find((candidate) => candidate.culture === languageCode);
    return hasNonEmptyValue(resource);
  });

export const getCompletenessCellValue = (
  resources: IBlocksLanguageKey["resources"],
  languageListData?: ILanguageConfig[],
): string => {
  if (!languageListData || languageListData.length === 0) return "No translation";
  if (!resources || resources.length === 0) return "No translation";

  const languageCodes = languageListData.map((language) => language.languageCode);

  // Check if any resource belongs to an active language and has a non-empty value
  const hasAnyActiveLanguageWithValue = resources.some(
    (resource) => languageCodes.includes(resource.culture) && hasNonEmptyValue(resource),
  );

  // If no active language has a resource with a non-empty value, return "No translation"
  if (!hasAnyActiveLanguageWithValue) return "No translation";

  return isKeyComplete(resources, languageCodes) ? "Complete" : "Partial";
};

const findResourceByCulture = (
  resources: IBlocksLanguageKey["resources"],
  languageCode: string,
): IBlocksLanguageKey["resources"][number] | undefined =>
  resources?.find((candidate) => candidate.culture === languageCode);

interface UseLanguageTableColumnsOptions {
  expandedRowId: string | null;
  languageListData?: ILanguageConfig[];
  languageModules?: (Pick<IModuleGets, "itemId" | "moduleName"> &
    Partial<Pick<IModuleGets, "createDate">>)[];
  /** True while the module list may not yet include modules created by an import. */
  isLanguageModulesPending?: boolean;
  onSortChange: (sort: SortValue) => void;
  onToggleExpanded: (itemId: string) => void;
  selectedLanguages: string[];
  selectedOptionalColumns: string[];
  sortQueryParams: SortValue;
  translatingKeys: Set<string>;
  /**
   * Overrides the header checkbox's "Select all" label and adds it as a tooltip, e.g. to say that
   * only the loaded rows of a progressively loaded view are selected.
   */
  selectAllLabel?: string;
  /**
   * Unticking the header checkbox clears the whole selection rather than only the shown rows, for
   * a view whose selection can include rows that are no longer loaded.
   */
  clearSelectionOnUntickAll?: boolean;
}

const buildLanguageColumns = (
  selectedLanguages: string[],
  languageListData: ILanguageConfig[] | undefined,
  translatingKeys: Set<string> | undefined,
  t: TFunction,
): ColumnDef<IBlocksLanguageKey>[] =>
  selectedLanguages.map((languageCode) => {
    const language = languageListData?.find((candidate) => candidate.languageCode === languageCode);
    const direction = getTextDirection(languageCode);
    const header = (
      <div className="w-[300px] md:w-[200px]">
        <div className="font-bold text-medium-emphasis flex items-center gap-1">
          {language?.languageName ?? languageCode}{" "}
          {language?.isDefault ? t("USE_LANGUAGE_TABLE_COLUMNS.DEFAULT_SUFFIX") : null}
        </div>
      </div>
    );

    const cell = ({ row }: { row: Row<IBlocksLanguageKey> }) => {
      const isTranslating = translatingKeys?.has(row.original.itemId) ?? false;
      const resource = findResourceByCulture(row.original.resources, languageCode);
      const hasValue = hasNonEmptyValue(resource);

      if (isTranslating && !hasValue) {
        return (
          <span className="text-blue-600 font-medium">
            {t("USE_LANGUAGE_TABLE_COLUMNS.TRANSLATING")}
          </span>
        );
      }

      return (
        <CopyableTableValue
          value={hasValue ? resource?.value : null}
          displayValue={hasValue ? undefined : "_"}
          dir={hasValue ? direction : undefined}
          label={t("USE_LANGUAGE_TABLE_COLUMNS.LANGUAGE_VALUE", {
            language: language?.languageName ?? languageCode,
          })}
          className="ml-2 sm:ml-0"
          valueClassName="line-clamp-4"
        />
      );
    };

    return {
      accessorKey: `resources.${languageCode}` as const,
      header: () => header,
      cell,
    };
  });

export const useLanguageTableColumns = ({
  expandedRowId,
  languageListData,
  languageModules,
  isLanguageModulesPending = false,
  onSortChange,
  onToggleExpanded,
  selectedLanguages,
  selectedOptionalColumns,
  sortQueryParams,
  translatingKeys,
  selectAllLabel,
  clearSelectionOnUntickAll = false,
}: UseLanguageTableColumnsOptions) => {
  const { t } = useT(LOCALIZATION_LANGUAGE_TABLE_MODULE);
  const moduleBadgeColors = useMemo(
    () => buildModuleBadgeColorMap(languageModules),
    [languageModules],
  );
  return useMemo<ColumnDef<IBlocksLanguageKey>[]>(
    () => [
      {
        id: "select",
        header: ({ table }) => {
          let checked: boolean | "indeterminate" = false;
          if (table.getIsAllPageRowsSelected()) checked = true;
          else if (table.getIsSomePageRowsSelected()) checked = "indeterminate";

          return (
            <Checkbox
              checked={checked}
              onCheckedChange={(value) =>
                !value && clearSelectionOnUntickAll
                  ? table.resetRowSelection(true)
                  : table.toggleAllPageRowsSelected(!!value)
              }
              aria-label={selectAllLabel ?? t("USE_LANGUAGE_TABLE_COLUMNS.SELECT_ALL")}
              title={selectAllLabel}
            />
          );
        },
        cell: ({ row }) => (
          <Checkbox
            checked={row.getIsSelected()}
            onCheckedChange={(value) => row.toggleSelected(!!value)}
            onClick={(event) => event.stopPropagation()}
            aria-label={t("USE_LANGUAGE_TABLE_COLUMNS.SELECT_ROW")}
          />
        ),
        enableSorting: false,
        enableHiding: false,
      },
      {
        id: "actions",
        enableHiding: false,
        cell: ({ row }) => {
          const isExpanded = expandedRowId === row.original.itemId;
          return (
            <Button
              variant="ghost"
              className="h-8 w-8 p-0"
              aria-label={
                isExpanded
                  ? t("USE_LANGUAGE_TABLE_COLUMNS.COLLAPSE_KEY", { name: row.original.keyName })
                  : t("USE_LANGUAGE_TABLE_COLUMNS.EXPAND_KEY", { name: row.original.keyName })
              }
              aria-expanded={isExpanded}
              onClick={(event) => {
                event.stopPropagation();
                onToggleExpanded(row.original.itemId);
              }}
              onPointerDown={(event) => event.stopPropagation()}
              onKeyDown={(event) => event.stopPropagation()}
            >
              <ChevronRight
                width={20}
                height={20}
                className={`transition-transform duration-200 ${isExpanded ? "rotate-90" : ""}`}
              />
            </Button>
          );
        },
      },
      {
        accessorKey: "keyName",
        header: () => (
          <div className="w-[300px] md:w-[200px]">
            <FilterControls.SortHeader
              label={t("USE_LANGUAGE_TABLE_COLUMNS.KEY")}
              id="KeyName"
              value={sortQueryParams}
              onChange={onSortChange}
            />
          </div>
        ),
        cell: ({ row }) => (
          <div className="flex min-w-0 flex-col gap-1">
            <KeyNameCell keyName={row.getValue("keyName")} />
            <GlossaryIssueBadge
              violations={row.original.glossaryViolations}
              className="ml-2 sm:ml-0"
            />
          </div>
        ),
      },
      {
        accessorKey: "moduleId",
        header: t("USE_LANGUAGE_TABLE_COLUMNS.MODULE"),
        cell: ({ row }) => {
          const keyModule = languageModules?.find(
            (languageModule) => languageModule.itemId === row.getValue("moduleId"),
          );
          if (!keyModule) {
            return isLanguageModulesPending ? (
              <span className="ml-2 sm:ml-0 text-xs text-low-emphasis">
                {t("USE_LANGUAGE_TABLE_COLUMNS.LOADING")}
              </span>
            ) : null;
          }

          return (
            <CopyableTableValue
              value={keyModule.moduleName}
              label={t("USE_LANGUAGE_TABLE_COLUMNS.MODULE_NAME_LABEL")}
              className="ml-2 sm:ml-0 sm:w-[150px]"
              valueClassName={cn(
                MODULE_BADGE_BASE_CLASS,
                getModuleBadgeColorClass(keyModule.itemId, moduleBadgeColors),
              )}
            />
          );
        },
        filterFn: (row, id, filterValue: { text?: string; types?: string[] }) =>
          filterValue.types ? filterValue.types.includes(row.getValue(id)) : true,
      },
      ...(selectedOptionalColumns.includes("completeness")
        ? [
            {
              accessorKey: "resources",
              header: () => <span>{t("USE_LANGUAGE_TABLE_COLUMNS.COMPLETENESS")}</span>,
              cell: ({ row }: { row: Row<IBlocksLanguageKey> }) => (
                <CompletenessBadge
                  value={getCompletenessCellValue(row.original.resources, languageListData)}
                />
              ),
              enableHiding: true,
            } as ColumnDef<IBlocksLanguageKey>,
          ]
        : []),
      ...buildLanguageColumns(selectedLanguages, languageListData, translatingKeys, t),
      ...(selectedOptionalColumns.includes("createDate")
        ? [
            {
              accessorKey: "createDate",
              header: () => (
                <div className="w-[150px]">
                  <FilterControls.SortHeader
                    label={t("USE_LANGUAGE_TABLE_COLUMNS.CREATED_DATE")}
                    id="CreateDate"
                    value={sortQueryParams}
                    onChange={onSortChange}
                    defaultDescending
                  />
                </div>
              ),
              cell: ({ row }: { row: Row<IBlocksLanguageKey> }) => (
                <DateCell value={row.original.createDate} />
              ),
              enableSorting: true,
              enableHiding: true,
            } as ColumnDef<IBlocksLanguageKey>,
          ]
        : []),
      ...(selectedOptionalColumns.includes("lastUpdateDate")
        ? [
            {
              accessorKey: "lastUpdateDate",
              header: () => (
                <div className="w-[190px] whitespace-nowrap">
                  <FilterControls.SortHeader
                    label={t("USE_LANGUAGE_TABLE_COLUMNS.LAST_UPDATED_DATE")}
                    id="LastUpdateDate"
                    value={sortQueryParams}
                    onChange={onSortChange}
                    defaultDescending
                  />
                </div>
              ),
              cell: ({ row }: { row: Row<IBlocksLanguageKey> }) => (
                <DateCell value={row.original.lastUpdateDate} />
              ),
              enableSorting: true,
              enableHiding: true,
            } as ColumnDef<IBlocksLanguageKey>,
          ]
        : []),
    ],
    [
      expandedRowId,
      languageListData,
      languageModules,
      moduleBadgeColors,
      isLanguageModulesPending,
      onSortChange,
      onToggleExpanded,
      selectedLanguages,
      selectedOptionalColumns,
      sortQueryParams,
      translatingKeys,
      selectAllLabel,
      clearSelectionOnUntickAll,
      t,
    ],
  );
};
