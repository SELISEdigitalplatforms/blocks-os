import { Fragment, useState, type ReactNode } from "react";
import type { LucideIcon } from "lucide-react";
import { ChevronRight, Search } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import "@/modules/logic/function-app/components/settings-editor/settings-editor.css";

export type StatusTone = "plain" | "ok" | "warn" | "error";

export interface ISettingsMenuItem {
  id: string;
  label: string;
  icon: LucideIcon;
  status?: { text: string; tone: StatusTone };
  /** Words the search box finds this section by (besides its label). */
  keywords: string[];
  /** Shown at the bottom of the menu, in red. */
  danger?: boolean;
}

/** A titled group of menu items ("PROJECT · all functions"). */
export interface ISettingsMenuGroup {
  id: string;
  label: string;
  /** Small text at the right of the title ("only you"). */
  note?: string;
  items: ISettingsMenuItem[];
}

interface ISettingsLayoutProps {
  /** The middleware name, first part of the breadcrumb (when `crumbs` is not given). */
  name?: string;
  /** The whole breadcrumb ("Settings", "Project", "Packages"); the last one is the current page. */
  crumbs?: string[];
  items?: ISettingsMenuItem[];
  /** Menu groups, instead of `items`. */
  groups?: ISettingsMenuGroup[];
  /** Shown above the menu (the function view's "← All functions" and name switcher). */
  menuHead?: ReactNode;
  active: string;
  onSelect: (id: string) => void;
  children: ReactNode;
}

const NO_ITEMS: ISettingsMenuItem[] = [];

const matches = (item: ISettingsMenuItem, text: string) =>
  [item.label, ...item.keywords].some((word) => word.toLowerCase().includes(text));

const MenuButton = ({ item, active, onSelect }: Readonly<{ item: ISettingsMenuItem; active: boolean; onSelect: () => void }>) => {
  const Icon = item.icon;
  return (
    <button type="button" className={`se-menu-item ${item.danger ? "se-menu-danger" : ""}`} aria-current={active} onClick={onSelect}>
      <Icon size={14} aria-hidden />
      <span className="se-menu-label">{item.label}</span>
      {item.status && (
        <span className="se-menu-status" data-tone={item.status.tone}>
          {item.status.text}
        </span>
      )}
    </button>
  );
};

const ItemList = ({ items, active, onSelect }: Readonly<{ items: ISettingsMenuItem[]; active: string; onSelect: (id: string) => void }>) => (
  <>
    {[...items.filter((item) => !item.danger), ...items.filter((item) => item.danger)].map((item) => (
      <MenuButton key={item.id} item={item} active={item.id === active} onSelect={() => onSelect(item.id)} />
    ))}
  </>
);

/**
 * The frame of a settings tab: breadcrumb, a search box that narrows the menu, the menu (in groups, with each item's
 * status) on the left, and the selected page on the right.
 */
export const SettingsLayout = ({ name = "", crumbs, items = NO_ITEMS, groups, menuHead, active, onSelect, children }: Readonly<ISettingsLayoutProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [search, setSearch] = useState("");
  const text = search.trim().toLowerCase();
  const allGroups: ISettingsMenuGroup[] = groups ?? [{ id: "all", label: "", items }];
  const all = allGroups.flatMap((group) => group.items);
  const shown = allGroups.map((group) => ({ ...group, items: text ? group.items.filter((item) => matches(item, text)) : group.items }));
  const nothing = shown.every((group) => group.items.length === 0);
  const current = all.find((item) => item.id === active);
  const trail = crumbs ?? [name, t("SETTINGS_TAB.SETTINGS"), ...(current ? [current.label] : [])];

  const changeSearch = (value: string) => {
    setSearch(value);
    const first = all.find((item) => matches(item, value.trim().toLowerCase()));
    if (value.trim() && first) onSelect(first.id);
  };

  return (
    <div className="se">
      <nav className="se-crumbs" aria-label={t("WORKBENCH.BREADCRUMBS")}>
        {trail.map((part, index) => (
          <Fragment key={trail.slice(0, index + 1).join("/")}>
            {index > 0 && <ChevronRight size={12} aria-hidden />}
            <span aria-current={index === trail.length - 1 ? "page" : undefined}>{part}</span>
          </Fragment>
        ))}
      </nav>
      <div className="se-search">
        <div className="se-search-box">
          <Search size={14} aria-hidden />
          <input
            className="se-input"
            type="search"
            value={search}
            placeholder={t("SETTINGS_TAB.SEARCH")}
            aria-label={t("SETTINGS_TAB.SEARCH")}
            onChange={(event) => changeSearch(event.target.value)}
          />
        </div>
        <span className="se-hint">
          {t("SETTINGS_TAB.OPEN_WITH")} <kbd className="se-kbd">{t("SETTINGS_TAB.SHORTCUT")}</kbd>
        </span>
      </div>
      <div className="se-body">
        <nav className="se-menu" aria-label={t("SETTINGS_TAB.SETTINGS")}>
          {menuHead}
          {nothing && <span className="se-hint px-4">{t("SETTINGS_TAB.NO_MATCH")}</span>}
          {shown
            .filter((group) => group.items.length > 0)
            .map((group) => (
              <fieldset key={group.id} className="se-menu-group" aria-label={group.label || undefined}>
                {group.label && (
                  <div className="se-menu-title">
                    <span>{group.label}</span>
                    {group.note && <span className="se-menu-note">{group.note}</span>}
                  </div>
                )}
                <ItemList items={group.items} active={active} onSelect={onSelect} />
              </fieldset>
            ))}
        </nav>
        <div className="se-content">{children}</div>
      </div>
    </div>
  );
};
