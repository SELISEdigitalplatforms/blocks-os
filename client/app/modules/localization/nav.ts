import { tStatic } from "@seliseblocks/genesis-os/i18n";
import { BookText, Blocks, Cog, FileText, Languages, Puzzle } from "lucide-react";
import type { Menu } from "@/models/menu-models";
import "./i18n";

/** Read when the sidebar renders (getters), so a language change shows up without rebuilding the constants. */
const text = (key: string) => tStatic("localization.shared", key);

/** The localization service entries of the dashboard sidebar (the old localization console's menu). */
const localizationMenus: Menu[] = [
  {
    type: "menu",
    id: "service-localization__language",
    get name() {
      return text("NAVIGATION.TRANSLATIONS");
    },
    path: "/app/services/language",
    icon: Languages,
  },
  {
    type: "menu",
    id: "service-localization__module",
    get name() {
      return text("NAVIGATION.MODULES");
    },
    path: "/app/services/modules",
    icon: Blocks,
  },
  {
    type: "menu",
    id: "service-localization__glossary",
    get name() {
      return text("NAVIGATION.GLOSSARY");
    },
    path: "/app/services/glossary",
    icon: BookText,
  },
  {
    type: "menu",
    id: "service-localization__language-configuration",
    get name() {
      return text("NAVIGATION.CONFIGURATION");
    },
    path: "/app/services/configure",
    icon: Cog,
  },
  {
    type: "menu",
    id: "service-localization__extension-guides",
    get name() {
      return text("NAVIGATION.EXTENSION_GUIDES");
    },
    path: "/app/services/extension-guides",
    icon: FileText,
  },
  {
    type: "menu",
    id: "service-localization__wordpress-plugin-guide",
    get name() {
      return text("NAVIGATION.WORDPRESS_PLUGIN_GUIDE");
    },
    path: "/app/services/wordpress-plugin-guide",
    icon: Puzzle,
  },
];

/** The group the os sidebar shows for the localization service. */
export const localizationMenuGroup: Menu = {
  type: "menu",
  id: "localization",
  get name() {
    return text("NAVIGATION.LOCALIZATION");
  },
  path: "/app/services/language",
  icon: Languages,
  children: localizationMenus,
};
