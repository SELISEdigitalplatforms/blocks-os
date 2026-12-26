import { AlertTriangle, ChevronDown, ChevronRight, Layers, Search } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { Input } from "@/components/ui-kits/input/input";
import { cn } from "@/lib/utils";
import type { IProjectFeature } from "@blocks-identifier/models/project-access.model";
import { holdsAnyIn, markOfGroup, markOfMenu, type EnvDraft } from "./grant-model";
import type { AccessColumn } from "./access-table";
import type { MenuGroup } from "./all-menus-table";
import { EnvCountPill, MarkPill } from "./mark";
import { I18N_MODULE } from "./access-labels";

/** What is picked on the right. */
export type Selection =
  { kind: "all" } | { kind: "project"; id: string } | { kind: "feature"; id: string };

export interface ProjectMenuRow {
  id: string;
  name: string;
  feature: IProjectFeature;
  icon: typeof Layers;
}

interface MenuListProps {
  search: string;
  onSearch: (value: string) => void;
  projectMenus: ProjectMenuRow[];
  projectColumn: AccessColumn;
  groups: MenuGroup[];
  features: IProjectFeature[];
  columns: AccessColumn[];
  selection: Selection;
  onSelect: (selection: Selection) => void;
  collapsed: ReadonlySet<string>;
  onToggleGroup: (groupId: string) => void;
  featureName: (feature: IProjectFeature) => string;
  /** Menus that reach platform-wide data in the root project. */
  rootWarning: (featureId: string) => boolean;
  rootNote: (group: MenuGroup) => string | null;
  /** Whether a row matches the search (by menu name or action name). */
  matches: (feature: IProjectFeature, name: string) => boolean;
  isChanged: (selection: Selection) => boolean;
}

const MANY = 4;

/** The marks of one row: one per environment, or "5 of 8" with more than four environments. */
const RowMarks = ({
  columns,
  markFor,
  unit,
}: {
  columns: AccessColumn[];
  markFor: (draft: EnvDraft) => ReturnType<typeof markOfMenu>;
  unit: "actions" | "menus";
}) => {
  if (columns.length > MANY) {
    const count = columns.filter((column) => markFor(column.draft).kind !== "none").length;
    return <EnvCountPill count={count} total={columns.length} />;
  }
  return (
    <>
      {columns.map((column) => (
        <MarkPill
          key={column.key}
          mark={column.enabled ? markFor(column.draft) : { kind: "none" }}
          unit={unit}
          label={column.full}
          className="w-11"
        />
      ))}
    </>
  );
};

const rowClass = (active: boolean) =>
  cn(
    "flex min-h-11 w-full items-center gap-2 rounded-md px-3 py-1.5 text-left text-sm hover:bg-surface focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-blocks-primary-500",
    active && "bg-blocks-primary-50 text-blocks-primary-700",
  );

const ChangedDot = ({ label }: { label: string }) => (
  <span className="h-1.5 w-1.5 shrink-0 rounded-full bg-warning-500" title={label}>
    <span className="sr-only">{label}</span>
  </span>
);

/** The left side of the card: project menus, then console menus by group (§4). */
export const MenuList = ({
  search,
  onSearch,
  projectMenus,
  projectColumn,
  groups,
  features,
  columns,
  selection,
  onSelect,
  collapsed,
  onToggleGroup,
  featureName,
  rootWarning,
  rootNote,
  matches,
  isChanged,
}: MenuListProps) => {
  const { t } = useT(I18N_MODULE);
  const searching = search.trim().length > 0;
  const changedLabel = t("PROJECT_ACCESS.UNSAVED_CHANGES_HERE");
  const visibleProject = projectMenus.filter((menu) => matches(menu.feature, menu.name));
  const visibleGroups = groups
    .map((group) => ({
      ...group,
      features: group.features.filter((feature) => matches(feature, featureName(feature))),
    }))
    .filter((group) => group.features.length > 0);
  const nothing = visibleProject.length === 0 && visibleGroups.length === 0;
  const many = columns.length > MANY;

  return (
    <div className="flex flex-col gap-3">
      <div className="relative">
        <Search
          className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-medium-emphasis"
          aria-hidden
        />
        <Input
          type="search"
          value={search}
          onChange={(event) => onSearch(event.target.value)}
          placeholder={t("PROJECT_ACCESS.FIND_A_MENU_OR_ACTION")}
          aria-label={t("PROJECT_ACCESS.FIND_A_MENU_OR_ACTION")}
          className="h-11 pl-9"
        />
      </div>

      {nothing && (
        <output className="block px-1 text-sm text-medium-emphasis">
          {t("PROJECT_ACCESS.NO_MATCH")}
        </output>
      )}

      {visibleProject.length > 0 && (
        <section aria-label={t("PROJECT_ACCESS.PROJECT_MENUS")}>
          <div className="flex items-center justify-between px-3 pb-1 text-xs font-medium text-medium-emphasis">
            <span>{t("PROJECT_ACCESS.PROJECT_MENUS")}</span>
            <span>{t("PROJECT_ACCESS.WHOLE_PROJECT")}</span>
          </div>
          <ul className="flex flex-col">
            {visibleProject.map((menu) => {
              const item: Selection = { kind: "project", id: menu.id };
              const active = selection.kind === "project" && selection.id === menu.id;
              const Icon = menu.icon;
              return (
                <li key={menu.id}>
                  <button
                    type="button"
                    className={rowClass(active)}
                    aria-current={active ? "true" : undefined}
                    onClick={() => onSelect(item)}
                  >
                    <Icon className="h-4 w-4 shrink-0" aria-hidden />
                    <span className="min-w-0 flex-1 break-words">{menu.name}</span>
                    {isChanged(item) && <ChangedDot label={changedLabel} />}
                    <MarkPill
                      mark={markOfMenu(projectColumn.draft, menu.feature)}
                      label={projectColumn.full}
                      className="w-24"
                    />
                  </button>
                </li>
              );
            })}
          </ul>
        </section>
      )}

      {visibleGroups.length > 0 && (
        <section aria-label={t("PROJECT_ACCESS.CONSOLE_MENUS")} className="border-t pt-3">
          <div className="flex items-center gap-2 px-3 pb-1 text-xs font-medium text-medium-emphasis">
            <span className="flex-1">{t("PROJECT_ACCESS.CONSOLE_MENUS")}</span>
            {many ? (
              <span>{t("PROJECT_ACCESS.ENVIRONMENTS")}</span>
            ) : (
              columns.map((column) => (
                <span key={column.key} title={column.full} className="w-11 text-center">
                  {column.short}
                </span>
              ))
            )}
          </div>
          <ul className="flex flex-col">
            {!searching && (
              <li>
                <button
                  type="button"
                  className={rowClass(selection.kind === "all")}
                  aria-current={selection.kind === "all" ? "true" : undefined}
                  onClick={() => onSelect({ kind: "all" })}
                >
                  <Layers className="h-4 w-4 shrink-0" aria-hidden />
                  <span className="min-w-0 flex-1 break-words">
                    {t("PROJECT_ACCESS.ALL_CONSOLE_MENUS")}
                  </span>
                  <RowMarks
                    columns={columns}
                    unit="menus"
                    markFor={(draft) =>
                      draft.full ? { kind: "full" } : markOfGroup(draft, features)
                    }
                  />
                </button>
              </li>
            )}
            {visibleGroups.map((group) => {
              const open = searching || !collapsed.has(group.id);
              const note = rootNote(group);
              return (
                <li key={group.id || "general"}>
                  <button
                    type="button"
                    className="flex min-h-11 w-full items-center gap-2 px-3 py-1 text-left text-xs text-medium-emphasis hover:bg-surface"
                    aria-expanded={open}
                    onClick={() => onToggleGroup(group.id)}
                  >
                    {open ? (
                      <ChevronDown className="h-3.5 w-3.5 shrink-0" aria-hidden />
                    ) : (
                      <ChevronRight className="h-3.5 w-3.5 shrink-0" aria-hidden />
                    )}
                    <span className="min-w-0 flex-1 break-words">
                      {group.label}
                      {!open && (
                        <span className="ml-1">
                          {t("PROJECT_ACCESS.MENU_COUNT", { count: group.features.length })}
                        </span>
                      )}
                    </span>
                    {!open && (
                      <RowMarks
                        columns={columns}
                        unit="menus"
                        markFor={(draft) => markOfGroup(draft, group.features)}
                      />
                    )}
                  </button>
                  {open && note && <p className="px-3 pb-1 text-xs text-warning-700">{note}</p>}
                  {open && (
                    <ul className="flex flex-col">
                      {group.features.map((feature) => {
                        const item: Selection = { kind: "feature", id: feature.id };
                        const active = selection.kind === "feature" && selection.id === feature.id;
                        return (
                          <li key={feature.id}>
                            <button
                              type="button"
                              className={cn(rowClass(active), "pl-8")}
                              aria-current={active ? "true" : undefined}
                              onClick={() => onSelect(item)}
                            >
                              <span className="min-w-0 flex-1 break-words">
                                {featureName(feature)}
                              </span>
                              {rootWarning(feature.id) && (
                                <AlertTriangle
                                  className="h-3.5 w-3.5 shrink-0 text-warning-700"
                                  aria-label={t("PROJECT_ACCESS.REACHES_PLATFORM_DATA")}
                                />
                              )}
                              {isChanged(item) && <ChangedDot label={changedLabel} />}
                              <RowMarks
                                columns={columns}
                                unit="actions"
                                markFor={(draft) => markOfMenu(draft, feature)}
                              />
                            </button>
                          </li>
                        );
                      })}
                    </ul>
                  )}
                </li>
              );
            })}
          </ul>
          <p className="px-3 pt-2 text-xs text-medium-emphasis">
            {many ? t("PROJECT_ACCESS.LEGEND_MANY") : t("PROJECT_ACCESS.LEGEND")}
          </p>
        </section>
      )}
    </div>
  );
};

/** Whether any environment column holds anything in these menus. */
export const anyHeld = (columns: AccessColumn[], features: IProjectFeature[]) =>
  columns.some((column) => column.draft.full || holdsAnyIn(column.draft, features));
