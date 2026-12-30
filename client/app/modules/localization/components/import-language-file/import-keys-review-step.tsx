import { Ban, FileText, Info, Loader2, TriangleAlert } from "lucide-react";
import { useId, useMemo } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { ImportStatusChip, ImportValuePair, type ImportStatus } from "@/components/import-review";
import { Input } from "@/components/ui-kits/input/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import { Pagination } from "@/modules/localization/components/shared/pagination/pagination";
import type {
  ILanguageConfig,
  ILanguageImportReview,
  ILanguageImportReviewKey,
  ILanguageImportReviewWarning,
  IModuleGets,
  LanguageImportKeyStatus,
} from "@/modules/localization/models/language";
import {
  MODULE_BADGE_BASE_CLASS,
  buildModuleBadgeColorMap,
  getModuleBadgeColorClass,
} from "@/modules/localization/utils/module-badge";
import { ImportKeysErrorBox } from "./import-keys-file-step";
import {
  REVIEW_PAGE_SIZE_OPTIONS,
  type ReviewStatusFilter,
  type useImportKeysReview,
} from "./use-import-keys-review";

const MODULE = "localization.tools";

const CHIP_STATUS: Record<LanguageImportKeyStatus, ImportStatus> = {
  new: "new",
  changed: "changed",
  unchanged: "same",
  blocked: "blocked",
};

/**
 * Focus for this dialog's fields. The UI kit's Select rings on any `:focus` with a 2px background-coloured
 * gap, so after a mouse pick the ring stayed on the trigger and drew a dark band on the shaded filter bar.
 * Here the ring is flush and shows only for keyboard focus (as on the dialog's buttons); an open list marks
 * its trigger with the primary border instead.
 */
export const IMPORT_FIELD_FOCUS_CLASS =
  "focus:ring-0 focus:ring-offset-0 focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-0 data-[state=open]:border-primary";

const STATUS_FILTERS: ReviewStatusFilter[] = ["all", "new", "changed", "unchanged", "blocked"];
const ALL_MODULES = "__all__";

type Props = {
  review: ILanguageImportReview;
  list: ReturnType<typeof useImportKeysReview>;
  /** An inline error above the list (a refused import). */
  error: { message: string; details: string[] } | null;
  /** The review is being run again (after a 409 or expiry). */
  refreshing: boolean;
  /** The tenant's modules, so a module's pill has the same colour as in the language table. */
  languageModules?: readonly IModuleGets[];
  /** The project's languages, for an XLF review's language name (spec #416 §4). */
  languages?: readonly ILanguageConfig[];
};

/**
 * An XLF review's settings in one line (spec #416 §4): "XLF · Language: {name} ({code}) · Module: {name}",
 * with "(new)" after a module the import creates. Null for other reviews.
 */
export const useXlfSummary = (
  review: ILanguageImportReview,
  languages: readonly ILanguageConfig[] | undefined,
  languageModules: readonly IModuleGets[] | undefined,
): string | null => {
  const { t } = useT(MODULE);
  if (review.format !== "xlf" || !review.xlfLanguage) return null;
  const code = review.xlfLanguage;
  const name = languages?.find((language) => language.languageCode === code)?.languageName ?? code;
  const reviewed = review.modules.find(
    (module) => !!review.xlfModuleId && module.moduleId === review.xlfModuleId,
  );
  const moduleName =
    reviewed?.moduleName ??
    languageModules?.find((module) => module.itemId === review.xlfModuleId)?.moduleName ??
    review.modules.find((module) => module.moduleName)?.moduleName ??
    review.xlfNewModuleName ??
    "";
  const isNew = review.modules.some((module) => module.moduleName === moduleName && module.isNew);
  return t("IMPORT_KEYS_DIALOG.XLF_SUMMARY", {
    language: t("IMPORT_KEYS_DIALOG.XLF_LANGUAGE_OPTION", { name, code }),
    module: isNew
      ? t("IMPORT_KEYS_DIALOG.XLF_SUMMARY_NEW_MODULE", { module: moduleName })
      : moduleName,
  });
};

/** A module the file would create has no colour yet: an outlined pill until it exists. */
const NEW_MODULE_BADGE_CLASS = "border-dashed border-primary/50 bg-primary/5 text-primary";
const NO_MODULE_BADGE_CLASS = "border-dashed border-border bg-transparent italic text-low-emphasis";

/** Module name -> its pill colour classes (same palette and order as the language table). */
type ModuleColorOf = (moduleName: string) => string;

const ModuleBadge = ({ name, colorOf }: { name: string; colorOf: ModuleColorOf }) => {
  const { t } = useT(MODULE);
  return (
    <span
      className={cn(MODULE_BADGE_BASE_CLASS, name ? colorOf(name) : NO_MODULE_BADGE_CLASS)}
      title={name || undefined}
      data-testid="import-review-module-badge"
    >
      {name || t("IMPORT_KEYS_DIALOG.NO_MODULE")}
    </span>
  );
};

const COUNT_COLOR = {
  new: "text-blue-700 dark:text-blue-300",
  changed: "text-warning-700 dark:text-warning-500",
  unchanged: "text-medium-emphasis",
  blocked: "text-red-700 dark:text-red-300",
} as const;

/** A per-module count: coloured by status when there is something, faded at zero. */
const CountCell = ({ value, kind }: { value: number; kind: keyof typeof COUNT_COLOR }) => (
  <td
    className={cn(
      "px-3 py-2 text-right tabular-nums",
      value > 0 ? cn("font-semibold", COUNT_COLOR[kind]) : "text-low-emphasis",
    )}
  >
    {value}
  </td>
);

const WarningCard = ({ text }: { text: string }) => (
  <div
    className="flex items-start gap-2 rounded-sm border border-warning-500/50 bg-warning-100 px-3 py-2 text-xs text-warning-800"
    data-testid="import-review-warning"
  >
    <TriangleAlert className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
    <p className="break-words">{text}</p>
  </div>
);

const KeyRow = ({ row, colorOf }: { row: ILanguageImportReviewKey; colorOf: ModuleColorOf }) => {
  const { t } = useT(MODULE);
  const hasKeyName = row.keyName.trim() !== "";
  return (
    <li
      className="flex flex-col gap-2.5 px-3 py-3 transition-colors hover:bg-muted/20"
      data-testid="import-review-key"
    >
      <div className="flex min-w-0 flex-wrap items-center gap-2">
        <ImportStatusChip status={CHIP_STATUS[row.status]} />
        <ModuleBadge name={row.moduleName} colorOf={colorOf} />
        {/* Read as "module · key" by screen readers, as before; the pill already separates them visually. */}
        <span className="sr-only"> · </span>
        <span
          className={cn(
            "min-w-0 break-all text-sm",
            hasKeyName ? "font-medium text-primary" : "italic text-low-emphasis",
          )}
          data-testid="import-review-key-name"
        >
          {hasKeyName ? row.keyName : t("IMPORT_KEYS_DIALOG.NO_KEY_NAME")}
        </span>
      </div>
      {row.status === "blocked" && row.reasonCode && (
        <p className="flex items-start gap-1.5 text-xs text-red-700 dark:text-red-300">
          <Ban className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
          {t(
            `IMPORT_KEYS_DIALOG.BLOCKED_${row.reasonCode === "emptyKeyName" ? "EMPTY_KEY_NAME" : "MISSING_MODULE"}`,
          )}
        </p>
      )}
      {row.changes.length > 0 && (
        <div className="flex flex-col divide-y divide-border overflow-hidden rounded-md border border-border bg-muted/10">
          {row.changes.map((change) => (
            <div key={change.culture} className="flex flex-col gap-2 px-3 py-2.5">
              <span className="w-fit rounded border border-border bg-background px-1.5 py-0.5 font-mono text-[11px] font-semibold text-medium-emphasis">
                {change.culture}
              </span>
              <ImportValuePair mine={change.current} incoming={change.incoming} />
              {change.current === change.incoming && (
                <p className="flex items-center gap-1.5 text-xs text-medium-emphasis">
                  <Info className="h-3.5 w-3.5 shrink-0" aria-hidden="true" />
                  {t("IMPORT_KEYS_DIALOG.CHARACTER_LENGTH_ONLY")}
                </p>
              )}
            </div>
          ))}
        </div>
      )}
    </li>
  );
};

/** Step 2: totals, warnings, modules, then the paged, filterable key list. */
export const ImportKeysReviewStep = ({
  review,
  list,
  error,
  refreshing,
  languageModules,
  languages,
}: Props) => {
  const { t } = useT(MODULE);
  const xlfSummary = useXlfSummary(review, languages, languageModules);
  const statusId = useId();
  const moduleId = useId();
  const searchId = useId();
  const searchHintId = useId();
  const { summary } = review;

  // A module's pill takes the colour it has in the language table; one the file would create is outlined.
  const colorOf = useMemo<ModuleColorOf>(() => {
    const colorMap = buildModuleBadgeColorMap(languageModules);
    const idByName = new Map<string, string>();
    for (const module of languageModules ?? []) idByName.set(module.moduleName, module.itemId);
    for (const module of review.modules) {
      if (module.moduleId) idByName.set(module.moduleName, module.moduleId);
    }
    return (moduleName) => {
      const moduleId = idByName.get(moduleName);
      return moduleId ? getModuleBadgeColorClass(moduleId, colorMap) : NEW_MODULE_BADGE_CLASS;
    };
  }, [languageModules, review.modules]);

  const parts = [
    summary.newKeys > 0 && t("IMPORT_KEYS_DIALOG.SUMMARY_NEW", { count: summary.newKeys }),
    summary.changedKeys > 0 &&
      t("IMPORT_KEYS_DIALOG.SUMMARY_CHANGED", { count: summary.changedKeys }),
    summary.unchangedKeys > 0 &&
      t("IMPORT_KEYS_DIALOG.SUMMARY_UNCHANGED", { count: summary.unchangedKeys }),
    summary.blockedKeys > 0 &&
      t("IMPORT_KEYS_DIALOG.SUMMARY_BLOCKED", { count: summary.blockedKeys }),
  ].filter(Boolean);

  const warningText = (warning: ILanguageImportReviewWarning) => {
    const samples = (warning.samples ?? []).join(", ");
    switch (warning.code) {
      case "unknownLanguages":
        return t("IMPORT_KEYS_DIALOG.WARNING_UNKNOWN_LANGUAGES", {
          count: warning.count,
          languages: review.languages.unknown.join(", ") || samples,
        });
      case "duplicateKeysInFile":
        return t("IMPORT_KEYS_DIALOG.WARNING_DUPLICATE_KEYS", { count: warning.count, samples });
      case "moduleIdNotFound":
        return t("IMPORT_KEYS_DIALOG.WARNING_MODULE_ID_NOT_FOUND", {
          count: warning.count,
          samples,
        });
      default:
        return null;
    }
  };

  const nothingToImport = summary.newKeys + summary.changedKeys === 0;
  const filterableModules = review.modules.filter((module) => module.moduleName);

  let liveText = "";
  if (refreshing) liveText = t("IMPORT_KEYS_DIALOG.CHECKING_AGAIN");
  else if (list.isFetching) liveText = t("IMPORT_KEYS_DIALOG.LOADING_KEYS");

  return (
    // The 1-unit inset keeps focus rings inside this scroll box, which would otherwise clip their outer edge.
    <div
      className="-m-1 flex min-h-0 flex-col gap-2 overflow-y-auto p-1"
      data-testid="import-review-step"
    >
      {/* Page loads and re-reviews are announced here (SPEC21 §4 accessibility). */}
      <p className="sr-only" aria-live="polite" data-testid="import-review-live">
        {liveText}
      </p>

      {xlfSummary && (
        <p className="text-xs text-medium-emphasis" data-testid="import-review-xlf-summary">
          {xlfSummary}
        </p>
      )}

      <div className="flex min-w-0 items-start gap-3 rounded-md border border-border bg-muted/20 px-3 py-2.5">
        <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-md bg-primary/10 text-primary">
          <FileText className="h-4 w-4" aria-hidden="true" />
        </div>
        <div className="flex min-w-0 flex-col gap-0.5">
          <p
            className="truncate text-sm font-semibold text-high-emphasis"
            title={review.fileName}
            data-testid="import-review-file-name"
          >
            {review.fileName}
          </p>
          {refreshing ? (
            <output className="flex items-center gap-2 text-xs text-medium-emphasis">
              <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
              {t("IMPORT_KEYS_DIALOG.CHECKING_AGAIN")}
            </output>
          ) : (
            <p className="text-xs text-medium-emphasis" data-testid="import-review-summary">
              {t("IMPORT_KEYS_DIALOG.SUMMARY", {
                count: summary.totalKeys,
                parts: parts.join(", "),
              })}
              {summary.newModules > 0 &&
                ` ${t("IMPORT_KEYS_DIALOG.SUMMARY_NEW_MODULES", { count: summary.newModules })}`}
            </p>
          )}
        </div>
      </div>

      {nothingToImport && (
        <p
          className="flex items-center gap-2 text-xs text-medium-emphasis"
          data-testid="import-nothing-to-import"
        >
          <Info className="h-3.5 w-3.5 shrink-0" aria-hidden="true" />
          {t("IMPORT_KEYS_DIALOG.NOTHING_TO_IMPORT_HINT")}
        </p>
      )}

      {review.warnings.map((warning) => {
        const text = warningText(warning);
        return text ? <WarningCard key={warning.code} text={text} /> : null;
      })}

      {error && <ImportKeysErrorBox error={error} testId="import-review-error" />}

      {review.modules.length > 0 && (
        <div
          className="shrink-0 overflow-x-auto rounded-md border border-border"
          data-testid="import-review-modules"
        >
          <table className="w-full min-w-[480px] text-left text-xs">
            <caption className="sr-only">{t("IMPORT_KEYS_DIALOG.MODULES_CAPTION")}</caption>
            <thead className="bg-muted/30 text-medium-emphasis">
              <tr className="border-b border-border">
                <th scope="col" className="px-3 py-2 font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_MODULE")}
                </th>
                <th scope="col" className="px-3 py-2 text-right font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_NEW")}
                </th>
                <th scope="col" className="px-3 py-2 text-right font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_CHANGED")}
                </th>
                <th scope="col" className="px-3 py-2 text-right font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_UNCHANGED")}
                </th>
                <th scope="col" className="px-3 py-2 text-right font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_BLOCKED")}
                </th>
              </tr>
            </thead>
            <tbody>
              {review.modules.map((module) => (
                <tr
                  key={module.moduleName}
                  className="border-b border-border transition-colors last:border-b-0 hover:bg-muted/20"
                  data-testid="import-review-module"
                >
                  <td className="max-w-[320px] px-3 py-2">
                    <span className="flex min-w-0 flex-wrap items-center gap-2">
                      <ModuleBadge name={module.moduleName} colorOf={colorOf} />
                      {module.isNew && <ImportStatusChip status="new" />}
                    </span>
                  </td>
                  <CountCell value={module.newKeys} kind="new" />
                  <CountCell value={module.changedKeys} kind="changed" />
                  <CountCell value={module.unchangedKeys} kind="unchanged" />
                  <CountCell value={module.blockedKeys} kind="blocked" />
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <div className="flex shrink-0 flex-wrap items-end gap-3 rounded-md border border-border bg-muted/20 p-3">
        <div className="flex flex-col gap-1">
          <label htmlFor={statusId} className="text-xs font-medium text-medium-emphasis">
            {t("IMPORT_KEYS_DIALOG.FILTER_STATUS")}
          </label>
          <Select
            value={list.statusFilter}
            onValueChange={(value) => list.setStatusFilter(value as ReviewStatusFilter)}
            disabled={refreshing}
          >
            <SelectTrigger
              id={statusId}
              className={cn("h-8 w-[150px]", IMPORT_FIELD_FOCUS_CLASS)}
              data-testid="import-filter-status"
            >
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {STATUS_FILTERS.map((status) => (
                <SelectItem key={status} value={status}>
                  {t(`IMPORT_KEYS_DIALOG.STATUS_${status.toUpperCase()}`)}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
        <div className="flex flex-col gap-1">
          <label htmlFor={moduleId} className="text-xs font-medium text-medium-emphasis">
            {t("IMPORT_KEYS_DIALOG.FILTER_MODULE")}
          </label>
          <Select
            value={list.moduleFilter ?? ALL_MODULES}
            onValueChange={(value) => list.setModuleFilter(value === ALL_MODULES ? null : value)}
            disabled={refreshing}
          >
            <SelectTrigger
              id={moduleId}
              className={cn("h-8 w-[180px]", IMPORT_FIELD_FOCUS_CLASS)}
              data-testid="import-filter-module"
            >
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={ALL_MODULES}>{t("IMPORT_KEYS_DIALOG.ALL_MODULES")}</SelectItem>
              {filterableModules.map((module) => (
                <SelectItem key={module.moduleName} value={module.moduleName}>
                  {module.moduleName}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
        <div className="flex min-w-[180px] flex-1 flex-col gap-1">
          <label htmlFor={searchId} className="text-xs font-medium text-medium-emphasis">
            {t("IMPORT_KEYS_DIALOG.FILTER_SEARCH")}
          </label>
          <Input
            id={searchId}
            className={cn("h-8", IMPORT_FIELD_FOCUS_CLASS)}
            value={list.searchText}
            onChange={(event) => list.setSearchText(event.target.value)}
            placeholder={t("IMPORT_KEYS_DIALOG.SEARCH_PLACEHOLDER")}
            aria-describedby={list.searchTooLong ? searchHintId : undefined}
            disabled={refreshing}
            data-testid="import-filter-search"
          />
        </div>
      </div>
      {list.searchTooLong && (
        <p id={searchHintId} className="text-xs text-error" data-testid="import-search-too-long">
          {t("IMPORT_KEYS_DIALOG.SEARCH_TOO_LONG")}
        </p>
      )}

      {!list.isLoading && !list.isError && (
        <p className="text-xs text-medium-emphasis" data-testid="import-review-total">
          {t("IMPORT_KEYS_DIALOG.KEYS_TOTAL", { count: list.totalCount })}
        </p>
      )}

      <div className="relative">
        {list.isFetching && !refreshing && (
          <Loader2
            className="absolute right-2 top-2 z-10 h-4 w-4 animate-spin text-medium-emphasis"
            aria-hidden="true"
            data-testid="import-review-page-loading"
          />
        )}
        {!list.isLoading && list.keys.length === 0 ? (
          <p
            className="rounded-md border border-dashed border-border py-6 text-center text-xs text-medium-emphasis"
            data-testid="import-review-empty"
          >
            {list.isError
              ? t("IMPORT_KEYS_DIALOG.KEYS_LOAD_FAILED")
              : t("IMPORT_KEYS_DIALOG.NO_MATCHING_KEYS")}
          </p>
        ) : (
          // `relative` makes the list the containing block of its rows' sr-only spans (absolutely positioned),
          // so the list clips them; otherwise they sit at their unscrolled offsets and stretch the step's
          // scroll box, leaving empty space below the pagination.
          <ul
            className="relative max-h-[50vh] divide-y divide-border overflow-y-auto rounded-md border border-border"
            aria-label={t("IMPORT_KEYS_DIALOG.KEYS_IN_FILE")}
            aria-busy={list.isFetching}
            data-testid="import-review-keys"
          >
            {list.keys.map((row) => (
              <KeyRow key={`${row.rowIndex}:${row.keyName}`} row={row} colorOf={colorOf} />
            ))}
          </ul>
        )}
      </div>

      {list.totalCount > 0 && (
        // Right-aligned with Rows per page, as under the language table and the other localization tables.
        <div
          className="flex shrink-0 items-center justify-end"
          data-testid="import-review-pagination"
        >
          <Pagination
            page={list.page}
            pageSize={list.pageSize}
            totalCount={list.totalCount}
            onChange={list.setPage}
            pageSizeOptions={REVIEW_PAGE_SIZE_OPTIONS}
            onPageSizeChange={list.setPageSize}
          />
        </div>
      )}
    </div>
  );
};
