import { tStatic } from "@seliseblocks/genesis-os/i18n";
import { Activity, FolderGit2, Mail } from "lucide-react";
import type { Menu } from "@/models/menu-models";
import "./i18n";

/** Read when the sidebar renders (getters), so a language change shows up without rebuilding the constants. */
const text = (key: string) => tStatic("monitor.shared", key);

/** The monitor area's entries of the dashboard sidebar (the old monitor console's menu). */
const monitorMenus: Menu[] = [
  {
    id: "monitor__monitor",
    type: "menu",
    get name() {
      return text("NAVIGATION_MENUS.MONITOR");
    },
    path: "/app/monitor/monitor",
    icon: Activity,
  },
  {
    id: "monitor__alert-recipients",
    type: "menu",
    get name() {
      return text("NAVIGATION_MENUS.ALERT_RECIPIENTS");
    },
    path: "/app/monitor/alert-recipients",
    icon: Mail,
  },
  {
    id: "monitor__repos",
    type: "menu",
    get name() {
      return text("NAVIGATION_MENUS.REPOS");
    },
    path: "/app/monitor/repos",
    icon: FolderGit2,
  },
];

/** The group the os sidebar shows for the monitor area. */
export const monitorMenuGroup: Menu = {
  id: "monitor",
  type: "menu",
  get name() {
    return text("NAVIGATION_MENUS.MONITOR");
  },
  path: "/app/monitor",
  icon: Activity,
  children: monitorMenus,
};
