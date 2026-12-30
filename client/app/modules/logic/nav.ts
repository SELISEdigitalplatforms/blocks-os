import { tStatic } from "@seliseblocks/genesis-os/i18n";
import { CalendarClock, Workflow } from "lucide-react";
import type { Menu } from "@/models/menu-models";
import { FunctionIcon, ProxyIcon } from "@/modules/logic/components/nav-icons";
import { SHARED_MODULE } from "@/modules/logic/i18n/shared";

/** Read when the sidebar renders (getters), so a language change shows up without rebuilding the constants. */
const text = (key: string) => tStatic(SHARED_MODULE, key);

/** The logic area's entries of the dashboard sidebar (the old logic console's menu: schedules, workflow, functions, proxy). */
const logicMenus: Menu[] = [
  {
    id: "service-schedule",
    type: "menu",
    get name() {
      return text("NAVIGATION_MENUS.SCHEDULES");
    },
    path: "/app/schedule",
    feature: "schedules",
    icon: CalendarClock,
  },
  {
    id: "service-workflow",
    type: "menu",
    get name() {
      return text("NAVIGATION_MENUS.WORKFLOW");
    },
    path: "/app/workflow",
    feature: "workflows",
    icon: Workflow,
  },
  {
    id: "service-functions",
    type: "menu",
    get name() {
      return text("NAVIGATION_MENUS.FUNCTIONS");
    },
    path: "/app/functions",
    feature: "functions",
    icon: FunctionIcon,
  },
  {
    id: "service-proxy",
    type: "menu",
    get name() {
      return text("NAVIGATION_MENUS.PROXY");
    },
    path: "/app/proxy",
    feature: "proxies",
    icon: ProxyIcon,
  },
];

/** The group the os sidebar shows for the logic area. */
export const logicMenuGroup: Menu = {
  id: "logic",
  type: "menu",
  get name() {
    return text("NAVIGATION_MENUS.LOGIC");
  },
  path: "/app/workflow",
  icon: Workflow,
  children: logicMenus,
};
