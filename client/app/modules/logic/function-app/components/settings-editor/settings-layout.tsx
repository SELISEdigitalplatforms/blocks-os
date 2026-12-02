import { useState, type ReactNode } from "react";
import type { LucideIcon } from "lucide-react";
import { ChevronRight, Search } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import "@/modules/logic/function-app/components/settings-editor/settings-editor.css";

export type StatusTone = "plain" | "warn" | "error";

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

interface ISettingsLayoutProps {
  /** The function id or middleware name, first part of the breadcrumb. */
  name: string;
  items: ISettingsMenuItem[];
  active: string;
  onSelect: (id: string) => void;
  children: ReactNode;
}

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

/**
 * The frame of a settings tab: breadcrumb, a search box that narrows the menu, the menu with each section's status on
 * the left, and the selected section on the right.
 */
export const SettingsLayout = ({ name, items, active, onSelect, children }: Readonly<ISettingsLayoutProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [search, setSearch] = useState("");
  const text = search.trim().toLowerCase();
  const shown = text ? items.filter((item) => matches(item, text)) : items;
  const current = items.find((item) => item.id === active);

  const changeSearch = (value: string) => {
    setSearch(value);
    const first = items.find((item) => matches(item, value.trim().toLowerCase()));
    if (value.trim() && first) onSelect(first.id);
  };

  return (
    <div className="se">
      <nav className="se-crumbs" aria-label={t("WORKBENCH.BREADCRUMBS")}>
        <span>{name}</span>
        <ChevronRight size={12} aria-hidden />
        <span>{t("SETTINGS_TAB.SETTINGS")}</span>
        {current && <ChevronRight size={12} aria-hidden />}
        {current && <span>{current.label}</span>}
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
          {shown.length === 0 && <span className="se-hint px-4">{t("SETTINGS_TAB.NO_MATCH")}</span>}
          {shown
            .filter((item) => !item.danger)
            .map((item) => (
              <MenuButton key={item.id} item={item} active={item.id === active} onSelect={() => onSelect(item.id)} />
            ))}
          {shown
            .filter((item) => item.danger)
            .map((item) => (
              <MenuButton key={item.id} item={item} active={item.id === active} onSelect={() => onSelect(item.id)} />
            ))}
        </nav>
        <div className="se-content">{children}</div>
      </div>
    </div>
  );
};
