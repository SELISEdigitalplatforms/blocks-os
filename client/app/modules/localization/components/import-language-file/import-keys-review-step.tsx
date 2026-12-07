import { Info, Loader2, TriangleAlert } from "lucide-react";
import { useId } from "react";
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
import { Pagination } from "@/modules/localization/components/shared/pagination/pagination";
import type {
  ILanguageImportReview,
  ILanguageImportReviewKey,
  ILanguageImportReviewWarning,
  LanguageImportKeyStatus,
} from "@/modules/localization/models/language";
import { ImportKeysErrorBox } from "./import-keys-file-step";
import type { ReviewStatusFilter, useImportKeysReview } from "./use-import-keys-review";

const MODULE = "localization.tools";

const CHIP_STATUS: Record<LanguageImportKeyStatus, ImportStatus> = {
  new: "new",
  changed: "changed",
  unchanged: "same",
  blocked: "blocked",
};

const STATUS_FILTERS: ReviewStatusFilter[] = ["all", "new", "changed", "unchanged", "blocked"];
const ALL_MODULES = "__all__";

type Props = {
  review: ILanguageImportReview;
  list: ReturnType<typeof useImportKeysReview>;
  /** An inline error above the list (a refused import). */
  error: { message: string; details: string[] } | null;
  /** The review is being run again (after a 409 or expiry). */
  refreshing: boolean;
};

const WarningCard = ({ text }: { text: string }) => (
  <div
    className="flex items-start gap-2 rounded-sm border border-warning-500/50 bg-warning-100 px-3 py-2 text-xs text-warning-800"
    data-testid="import-review-warning"
  >
    <TriangleAlert className="mt-0.5 h-3.5 w-3.5 shrink-0" aria-hidden="true" />
    <p className="break-words">{text}</p>
  </div>
);

const KeyRow = ({ row }: { row: ILanguageImportReviewKey }) => {
  const { t } = useT(MODULE);
  const moduleName = row.moduleName || t("IMPORT_KEYS_DIALOG.NO_MODULE");
  const keyName = row.keyName.trim() ? row.keyName : t("IMPORT_KEYS_DIALOG.NO_KEY_NAME");
  return (
    <li
      className="flex flex-col gap-2 border-b border-border py-2 last:border-b-0"
      data-testid="import-review-key"
    >
      <div className="flex min-w-0 flex-wrap items-center gap-2">
        <ImportStatusChip status={CHIP_STATUS[row.status]} />
        <span className="min-w-0 break-all font-mono text-xs">
          {moduleName} · {keyName}
        </span>
      </div>
      {row.status === "blocked" && row.reasonCode && (
        <p className="text-xs text-medium-emphasis">
          {t(
            `IMPORT_KEYS_DIALOG.BLOCKED_${row.reasonCode === "emptyKeyName" ? "EMPTY_KEY_NAME" : "MISSING_MODULE"}`,
          )}
        </p>
      )}
      {row.changes.map((change) => (
        <div key={change.culture} className="flex flex-col gap-1 pl-1">
          <p className="font-mono text-xs font-semibold text-medium-emphasis">{change.culture}</p>
          <ImportValuePair mine={change.current} incoming={change.incoming} />
          {change.current === change.incoming && (
            <p className="text-xs text-medium-emphasis">
              {t("IMPORT_KEYS_DIALOG.CHARACTER_LENGTH_ONLY")}
            </p>
          )}
        </div>
      ))}
    </li>
  );
};

/** Step 2: totals, warnings, modules, then the paged, filterable key list. */
export const ImportKeysReviewStep = ({ review, list, error, refreshing }: Props) => {
  const { t } = useT(MODULE);
  const statusId = useId();
  const moduleId = useId();
  const searchId = useId();
  const searchHintId = useId();
  const { summary } = review;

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
    <div className="flex min-h-0 flex-col gap-2 overflow-y-auto">
      {/* Page loads and re-reviews are announced here (SPEC21 §4 accessibility). */}
      <p className="sr-only" aria-live="polite" data-testid="import-review-live">
        {liveText}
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
        <div className="overflow-x-auto" data-testid="import-review-modules">
          <table className="w-full min-w-[480px] text-left text-xs">
            <caption className="sr-only">{t("IMPORT_KEYS_DIALOG.MODULES_CAPTION")}</caption>
            <thead className="text-medium-emphasis">
              <tr className="border-b border-border">
                <th scope="col" className="py-1.5 pr-2 font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_MODULE")}
                </th>
                <th scope="col" className="px-2 py-1.5 text-right font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_NEW")}
                </th>
                <th scope="col" className="px-2 py-1.5 text-right font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_CHANGED")}
                </th>
                <th scope="col" className="px-2 py-1.5 text-right font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_UNCHANGED")}
                </th>
                <th scope="col" className="py-1.5 pl-2 text-right font-medium">
                  {t("IMPORT_KEYS_DIALOG.COLUMN_BLOCKED")}
                </th>
              </tr>
            </thead>
            <tbody>
              {review.modules.map((module) => (
                <tr
                  key={module.moduleName}
                  className="border-b border-border last:border-b-0"
                  data-testid="import-review-module"
                >
                  <td className="py-1.5 pr-2">
                    <span className="flex flex-wrap items-center gap-2">
                      <span className="break-all font-mono">
                        {module.moduleName || t("IMPORT_KEYS_DIALOG.NO_MODULE")}
                      </span>
                      {module.isNew && <ImportStatusChip status="new" />}
                    </span>
                  </td>
                  <td className="px-2 py-1.5 text-right">{module.newKeys}</td>
                  <td className="px-2 py-1.5 text-right">{module.changedKeys}</td>
                  <td className="px-2 py-1.5 text-right">{module.unchangedKeys}</td>
                  <td className="py-1.5 pl-2 text-right">{module.blockedKeys}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      <div className="flex flex-wrap items-end gap-2">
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
              className="h-8 w-[150px]"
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
              className="h-8 w-[180px]"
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
            className="h-8"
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
            className="absolute right-1 top-1 h-4 w-4 animate-spin text-medium-emphasis"
            aria-hidden="true"
            data-testid="import-review-page-loading"
          />
        )}
        {!list.isLoading && list.keys.length === 0 ? (
          <p className="py-3 text-xs text-medium-emphasis" data-testid="import-review-empty">
            {list.isError
              ? t("IMPORT_KEYS_DIALOG.KEYS_LOAD_FAILED")
              : t("IMPORT_KEYS_DIALOG.NO_MATCHING_KEYS")}
          </p>
        ) : (
          <ul
            className="max-h-[50vh] overflow-y-auto pr-1"
            aria-label={t("IMPORT_KEYS_DIALOG.KEYS_IN_FILE")}
            aria-busy={list.isFetching}
            data-testid="import-review-keys"
          >
            {list.keys.map((row) => (
              <KeyRow key={`${row.rowIndex}:${row.keyName}`} row={row} />
            ))}
          </ul>
        )}
      </div>

      {list.totalCount > list.pageSize && (
        <Pagination
          page={list.page}
          pageSize={list.pageSize}
          totalCount={list.totalCount}
          onChange={list.setPage}
        />
      )}
    </div>
  );
};
