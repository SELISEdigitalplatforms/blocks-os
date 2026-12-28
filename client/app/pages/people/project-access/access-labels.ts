import { tStatic } from "@seliseblocks/genesis-os";
import { navText } from "@/constants/nav-text";
import { navigationMenus, platformAdminMenus } from "@/constants/navigation-menus";
import { environmentOptions } from "@/constants/environment-options";
import { leafMenus } from "@/lib/feature-access/menu-access";
import type { Menu } from "@/models/menu-models";
import type {
  IProjectFeature,
  IProjectFeatureOperation,
} from "@blocks-identifier/models/project-access.model";

export const I18N_MODULE = "os.people";

/** The text of a key, or `fallback` when no English text exists for it (C7). */
const textOr = (key: string, fallback: string) => {
  const text = tStatic(I18N_MODULE, key);
  return text && text !== key ? text : fallback;
};

/** `data-gateway::read-records` → `DATA_GATEWAY__READ_RECORDS`. */
const keyPart = (value: string) => value.toUpperCase().replace(/[^A-Z0-9]/g, "_");

const ALL_MENUS: Menu[] = [...navigationMenus, ...platformAdminMenus];

/** Features whose page has no sidebar entry of its own: Overview is open to everyone. */
const MENU_NAME_KEYS: Record<string, string> = { overview: "NAVIGATION_MENUS.OVERVIEW" };

/** A console menu's name: the same text as in the sidebar, else the server's label. */
export const featureName = (feature: Pick<IProjectFeature, "id" | "label">) => {
  const menu = leafMenus(ALL_MENUS).find((entry) => entry.feature === feature.id);
  if (menu) return menu.name;
  const key = MENU_NAME_KEYS[feature.id];
  if (key) return navText(key);
  return feature.label || feature.id;
};

/** A group's name: the sidebar's group of its first menu, else the server's group label. */
export const groupName = (groupId: string, first?: IProjectFeature) => {
  if (first) {
    const parent = ALL_MENUS.find(
      (menu) =>
        menu.type === "menu" &&
        menu.children?.some((child) => child.type === "menu" && child.feature === first.id),
    );
    if (parent?.type === "menu") return parent.name;
  }
  return groupId;
};

/** An action's name by operation id, else the server's label. */
export const operationName = (featureId: string, operation: IProjectFeatureOperation) =>
  textOr(
    `PROJECT_ACCESS_OPERATION.${keyPart(featureId)}__${keyPart(operation.id)}`,
    operation.label || operation.id,
  );

/** An action's warning by operation id, else the server's warning; null without one. */
export const operationWarning = (featureId: string, operation: IProjectFeatureOperation) => {
  if (!operation.warn) return null;
  return textOr(
    `PROJECT_ACCESS_WARNING.${keyPart(featureId)}__${keyPart(operation.id)}`,
    operation.warn,
  );
};

/** A feature's note (Overview has one in English), else the server's note; null without one. */
export const featureNote = (feature: IProjectFeature) =>
  textOr(`PROJECT_ACCESS_NOTE.${keyPart(feature.id)}`, feature.note ?? "") || null;

/** "Production". */
export const environmentName = (environment: string) =>
  environmentOptions.find((option) => option.value === environment)?.label ?? environment;

/** "Prod" for a column header; the full name goes in the tooltip. */
export const environmentShortName = (environment: string) =>
  textOr(`PROJECT_ACCESS.ENV_SHORT_${keyPart(environment)}`, environmentName(environment));

/** Project menus: their names, action names and warnings (the server sends ids only). */
export const PROJECT_MENU_KEYS: Record<string, string> = {
  environments: "PEOPLE_ACCESS_TAB.ENVIRONMENTS",
  people: "PEOPLE_ACCESS_TAB.PEOPLE",
  repositories: "PEOPLE_ACCESS_TAB.REPOSITORIES",
  settings: "PEOPLE_ACCESS_TAB.PROJECT_SETTINGS",
};

export const PROJECT_ACTION_KEYS: Record<string, string> = {
  "environments::view": "PEOPLE_ACCESS_TAB.VIEW_ENVIRONMENTS",
  "environments::migrate": "PEOPLE_ACCESS_TAB.START_MIGRATION",
  "people::view": "PEOPLE_ACCESS_TAB.VIEW_MEMBERS",
  "people::invite": "PEOPLE_ACCESS_TAB.INVITE_PEOPLE",
  "people::remove": "PEOPLE_ACCESS_TAB.REMOVE_ACCESS",
  "repositories::view": "PEOPLE_ACCESS_TAB.VIEW_REPOSITORIES",
  "repositories::add": "PEOPLE_ACCESS_TAB.ADD_REPOSITORY",
  "repositories::delete": "PEOPLE_ACCESS_TAB.DELETE_REPOSITORY",
  "settings::view": "PEOPLE_ACCESS_TAB.VIEW_SETTINGS",
  "settings::rename": "PEOPLE_ACCESS_TAB.RENAME_PROJECT",
};

export const PROJECT_WARNING_KEYS: Record<string, string> = {
  "environments::migrate": "PEOPLE_ACCESS_TAB.OVERWRITES_DATA_IN_THE_TARGET",
  "people::remove": "PEOPLE_ACCESS_TAB.REVOKES_A_PERSON",
  "repositories::delete": "PEOPLE_ACCESS_TAB.TEARS_DOWN_RUNNING_DEPLOYMENTS",
};

/** The text of a key in `keys`, or null when the id has none. */
export const textOf = (keys: Record<string, string>, id: string) =>
  keys[id] ? tStatic(I18N_MODULE, keys[id]) : null;
