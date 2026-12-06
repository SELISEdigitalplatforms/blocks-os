import { useMemo, useState, type ReactNode } from "react";
import { Loader2 } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import { Label } from "@/components/ui-kits/label/label";
import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";
import { SearchInput } from "@/components/search-input/search-input";

const MODULE = "localization.tools";

/** The Select all checkbox: checked when every shown row is selected, indeterminate when only some are. */
const selectAllStateOf = (
  selectedCount: number,
  visibleCount: number,
): boolean | "indeterminate" => {
  if (visibleCount > 0 && selectedCount === visibleCount) return true;
  if (selectedCount > 0) return "indeterminate";
  return false;
};

export type ExportScope = "all" | "selected";

export interface ExportSelectionItem {
  id: string;
  label: string;
}

export interface ExportSelectionStepProps {
  /** Prefix of the element ids, e.g. "export-module". */
  idPrefix: string;
  scope: ExportScope;
  onScopeChange: (scope: ExportScope) => void;
  allLabel: string;
  selectedLabel: string;
  items: readonly ExportSelectionItem[] | undefined;
  isLoading: boolean;
  isError: boolean;
  onRetry: () => void;
  loadFailedText: string;
  emptyText: string;
  /** When set, a search box filters the list; the text of the no-match line gets the query. */
  noMatchText?: (query: string) => string;
  searchPlaceholder?: string;
  selected: ReadonlySet<string>;
  onSelectedChange: (selected: Set<string>) => void;
}

/**
 * One "All / Selected" step of the export dialog, in the Data export picker's layout: radio buttons, then (for
 * Selected) an optional search, Select all for the shown rows, a checkbox per item and "{n} of {total} selected",
 * with loading, error-with-Retry, empty and no-match states.
 */
export function ExportSelectionStep({
  idPrefix,
  scope,
  onScopeChange,
  allLabel,
  selectedLabel,
  items,
  isLoading,
  isError,
  onRetry,
  loadFailedText,
  emptyText,
  noMatchText,
  searchPlaceholder,
  selected,
  onSelectedChange,
}: Readonly<ExportSelectionStepProps>) {
  const { t } = useT(MODULE);
  const [search, setSearch] = useState("");
  const searchable = noMatchText !== undefined;

  const visible = useMemo(() => {
    const needle = search.trim().toLowerCase();
    const all = items ?? [];
    return searchable && needle
      ? all.filter((item) => item.label.toLowerCase().includes(needle))
      : all;
  }, [items, search, searchable]);

  const visibleSelected = visible.filter((item) => selected.has(item.id)).length;
  const selectAllState = selectAllStateOf(visibleSelected, visible.length);

  const toggle = (id: string, checked: boolean) => {
    const next = new Set(selected);
    if (checked) next.add(id);
    else next.delete(id);
    onSelectedChange(next);
  };

  // Select all applies to the rows shown (the search result), not to hidden ones.
  const toggleAll = (checked: boolean) => {
    const next = new Set(selected);
    for (const item of visible) {
      if (checked) next.add(item.id);
      else next.delete(item.id);
    }
    onSelectedChange(next);
  };

  let body: ReactNode;
  if (isError) {
    body = (
      <div
        role="alert"
        className="flex flex-col items-start gap-2 rounded-sm border border-error/40 bg-error/5 p-2 text-xs text-error"
      >
        <p>{loadFailedText}</p>
        <Button
          type="button"
          size="sm"
          variant="ghost"
          className="border border-border/40"
          onClick={onRetry}
        >
          {t("common:RETRY")}
        </Button>
      </div>
    );
  } else if (isLoading || !items) {
    body = (
      <div className="flex items-center gap-2 p-3 text-xs text-muted-foreground">
        <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
        {t("common:LOADING")}
      </div>
    );
  } else if (items.length === 0) {
    body = <p className="p-3 text-xs text-muted-foreground">{emptyText}</p>;
  } else {
    body = (
      <div className="flex flex-col gap-2">
        {searchable && (
          <SearchInput
            value={search}
            onSearch={setSearch}
            placeholder={searchPlaceholder}
            isVisible
            setIsVisible={() => undefined}
          />
        )}
        {visible.length === 0 ? (
          <p className="p-3 text-xs text-muted-foreground">{noMatchText?.(search.trim())}</p>
        ) : (
          <div className="max-h-[40vh] overflow-y-auto rounded-sm border border-border/30">
            <div className="flex items-center gap-3 border-b border-border/30 px-3 py-2">
              <Checkbox
                id={`${idPrefix}-select-all`}
                checked={selectAllState}
                onCheckedChange={(checked) => toggleAll(checked === true)}
              />
              <Label
                htmlFor={`${idPrefix}-select-all`}
                className="cursor-pointer text-sm font-medium text-foreground/80"
              >
                {t("EXPORT_KEY.SELECT_ALL")}
              </Label>
            </div>
            <ul className="flex flex-col">
              {visible.map((item) => {
                const id = `${idPrefix}-item-${item.id}`;
                return (
                  <li key={item.id} className="flex items-start gap-3 px-3 py-2 text-sm">
                    <Checkbox
                      id={id}
                      checked={selected.has(item.id)}
                      onCheckedChange={(checked) => toggle(item.id, checked === true)}
                      className="mt-0.5 shrink-0"
                    />
                    <Label
                      htmlFor={id}
                      className="min-w-0 cursor-pointer break-words text-sm text-foreground/80"
                    >
                      {item.label}
                    </Label>
                  </li>
                );
              })}
            </ul>
          </div>
        )}
        <p className="text-xs text-muted-foreground" aria-live="polite">
          {t("EXPORT_KEY.N_OF_TOTAL_SELECTED", { count: selected.size, total: items.length })}
        </p>
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-3">
      <RadioGroup
        value={scope}
        onValueChange={(value) => onScopeChange(value as ExportScope)}
        className="space-y-2"
      >
        <div className="flex items-center gap-2">
          <RadioGroupItem value="all" id={`${idPrefix}-scope-all`} />
          <Label
            htmlFor={`${idPrefix}-scope-all`}
            className="cursor-pointer text-sm text-foreground/80"
          >
            {allLabel}
          </Label>
        </div>
        <div className="flex items-center gap-2">
          <RadioGroupItem value="selected" id={`${idPrefix}-scope-selected`} />
          <Label
            htmlFor={`${idPrefix}-scope-selected`}
            className="cursor-pointer text-sm text-foreground/80"
          >
            {selectedLabel}
          </Label>
        </div>
      </RadioGroup>
      {scope === "selected" && body}
    </div>
  );
}
