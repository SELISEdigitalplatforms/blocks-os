import { useMemo, useState } from "react";
import { Search } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Checkbox } from "@/components/ui-kits/checkbox/checkbox";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { cn } from "@/lib/utils";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";
import type {
  ImportRowChoice,
  JsonValue,
  PreviewRow,
} from "@/components/import-review/data-transfer.types";

export type ImportAction = ImportRowChoice["action"];

/** Short readable text of a value for a change list; long JSON is cut. Null for no value. */
export const shownValue = (value: JsonValue): string | null => {
  if (value === null || value === undefined || value === "") return null;
  const text = typeof value === "string" ? value : JSON.stringify(value);
  return text.length > 120 ? `${text.slice(0, 117)}…` : text;
};

/** What a row does when the user leaves it alone: new → create, changed → update, same and blocked → skip. */
export const defaultImportAction = (row: PreviewRow): ImportAction => {
  if (row.status === "new") return "create";
  if (row.status === "changed") return "update";
  return "skip";
};

/** The action a ticked row takes: create for a new row, update for a matched one. */
export const includeAction = (row: PreviewRow): ImportAction =>
  row.status === "new" ? "create" : "update";

type Tab = "all" | "changes" | "new";

const LETTER: Record<PreviewRow["status"], { letter: string; className: string }> = {
  new: { letter: "N", className: "bg-success/15 text-success" },
  changed: { letter: "M", className: "bg-warning-100 text-warning-800" },
  same: { letter: "U", className: "bg-neutral-100 text-medium-emphasis" },
  blocked: { letter: "!", className: "bg-error/15 text-error" },
};

type ListProps = Readonly<{
  rows: PreviewRow[];
  actions: Record<string, ImportAction>;
  selectedKey: string | null;
  /** One short line under the name: what will happen, or what is missing. */
  describe: (row: PreviewRow) => { text: string; problem?: boolean };
  disabled?: boolean;
  onSelect: (key: string) => void;
  onActionChange: (key: string, action: ImportAction) => void;
}>;

/**
 * The left side of the import review: search, filter tabs (All, With changes, New) and one row per item with a tick
 * box, its name, one line and a status letter. Problem rows stay first in "With changes" so nothing is missed.
 */
export const ImportReviewList = ({
  rows,
  actions,
  selectedKey,
  describe,
  disabled,
  onSelect,
  onActionChange,
}: ListProps) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  const [tab, setTab] = useState<Tab>("all");
  const [search, setSearch] = useState("");

  const counts = useMemo(
    () => ({
      all: rows.length,
      changes: rows.filter((r) => r.status === "changed").length,
      new: rows.filter((r) => r.status === "new").length,
    }),
    [rows],
  );

  const shown = rows.filter((row) => {
    if (tab === "changes" && row.status !== "changed") return false;
    if (tab === "new" && row.status !== "new") return false;
    const term = search.trim().toLowerCase();
    return !term || (row.name ?? "").toLowerCase().includes(term);
  });

  const tabs: { key: Tab; label: string }[] = [
    { key: "all", label: t("IMPORT_REVIEW_LIST.ALL") },
    { key: "changes", label: t("IMPORT_REVIEW_LIST.WITH_CHANGES") },
    { key: "new", label: t("IMPORT_REVIEW_LIST.NEW") },
  ];

  return (
    <div
      className="flex min-h-0 w-[300px] shrink-0 flex-col border-r"
      data-testid="import-review-list"
    >
      <div className="flex flex-col gap-2.5 border-b p-3">
        <label className="flex h-9 items-center gap-2 rounded-md border px-2.5 text-medium-emphasis focus-within:ring-2 focus-within:ring-ring">
          <Search aria-hidden="true" className="h-4 w-4 shrink-0" />
          <input
            value={search}
            onChange={(event) => setSearch(event.target.value)}
            placeholder={t("IMPORT_REVIEW_LIST.SEARCH")}
            aria-label={t("IMPORT_REVIEW_LIST.SEARCH")}
            className="w-full bg-transparent text-sm text-high-emphasis outline-hidden"
          />
        </label>
        <div
          role="tablist"
          aria-label={t("IMPORT_REVIEW_LIST.FILTER")}
          className="flex gap-0.5 rounded-md bg-neutral-100 p-0.5"
        >
          {tabs.map(({ key, label }) => (
            <button
              key={key}
              type="button"
              role="tab"
              aria-selected={tab === key}
              onClick={() => setTab(key)}
              className={cn(
                "h-7 flex-1 whitespace-nowrap rounded px-1.5 text-xs font-medium",
                tab === key ? "bg-background text-high-emphasis shadow-xs" : "text-medium-emphasis",
              )}
            >
              {label} {counts[key]}
            </button>
          ))}
        </div>
      </div>
      <ul className="min-h-0 flex-1 overflow-y-auto">
        {shown.map((row) => {
          const action = actions[row.key] ?? "skip";
          const current = row.key === selectedKey;
          const line = describe(row);
          const status = LETTER[row.status];
          const name = row.name || t("IMPORT_REVIEW_LIST.UNNAMED");
          return (
            <li
              key={row.key}
              className={cn(
                "flex items-start gap-2.5 border-l-[3px] px-3 py-2.5",
                current
                  ? "border-l-primary bg-primary/5"
                  : "border-l-transparent hover:bg-neutral-50",
              )}
              data-testid="import-review-row"
            >
              <Checkbox
                className="mt-0.5"
                checked={action !== "skip"}
                disabled={disabled || row.status === "blocked"}
                aria-label={t("IMPORT_REVIEW_LIST.INCLUDE", { name })}
                onCheckedChange={(checked) =>
                  onActionChange(row.key, checked === true ? includeAction(row) : "skip")
                }
              />
              <button
                type="button"
                aria-current={current ? "true" : undefined}
                onClick={() => onSelect(row.key)}
                className="flex min-w-0 flex-1 items-start gap-2 text-left"
              >
                <span className="flex min-w-0 flex-1 flex-col gap-0.5">
                  <span
                    className={cn(
                      "truncate text-sm",
                      current ? "font-semibold" : "font-medium",
                      row.status === "blocked" && "text-low-emphasis",
                    )}
                  >
                    {name}
                  </span>
                  <span
                    className={cn("text-xs", line.problem ? "text-error" : "text-medium-emphasis")}
                  >
                    {line.text}
                  </span>
                </span>
                <span
                  title={t(`IMPORT_STATUS_CHIP.${row.status.toUpperCase()}`)}
                  className={cn(
                    "flex h-5 w-5 shrink-0 items-center justify-center rounded text-[11px] font-bold",
                    status.className,
                  )}
                >
                  {status.letter}
                </span>
              </button>
            </li>
          );
        })}
        {shown.length === 0 ? (
          <li className="p-4 text-center text-sm text-medium-emphasis">
            {t("IMPORT_REVIEW_LIST.NONE")}
          </li>
        ) : null}
      </ul>
    </div>
  );
};

/** "Update the one here / Add as a copy / Skip" for a row that matches an item here. */
export const ImportActionSelect = ({
  name,
  value,
  disabled,
  onChange,
}: Readonly<{
  name: string;
  value: ImportAction;
  disabled?: boolean;
  onChange: (action: ImportAction) => void;
}>) => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  return (
    <Select
      value={value}
      disabled={disabled}
      onValueChange={(next) => onChange(next as ImportAction)}
    >
      <SelectTrigger
        aria-label={t("IMPORT_REVIEW_LIST.WHAT_TO_DO", { name })}
        className="h-8 w-auto min-w-[180px] text-sm"
      >
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        <SelectItem value="update">{t("IMPORT_REVIEW_LIST.UPDATE")}</SelectItem>
        <SelectItem value="copy">{t("IMPORT_REVIEW_LIST.COPY")}</SelectItem>
        <SelectItem value="skip">{t("IMPORT_REVIEW_LIST.SKIP")}</SelectItem>
      </SelectContent>
    </Select>
  );
};

/** The legend of the change cues: outline and symbol, never colour alone. */
export const ImportChangeLegend = () => {
  const { t } = useT(IMPORT_REVIEW_MODULE);
  const items = [
    { label: t("IMPORT_REVIEW_LIST.ADDED"), className: "border-success" },
    { label: t("IMPORT_REVIEW_LIST.CHANGED"), className: "border-warning-500" },
    { label: t("IMPORT_REVIEW_LIST.REMOVED"), className: "border-dashed border-error" },
  ];
  return (
    <span className="ms-auto flex items-center gap-3.5 text-xs text-medium-emphasis">
      {items.map((item) => (
        <span key={item.label} className="flex items-center gap-1.5">
          <i
            aria-hidden="true"
            className={cn("block h-2.5 w-2.5 rounded-sm border-2", item.className)}
          />
          {item.label}
        </span>
      ))}
    </span>
  );
};
