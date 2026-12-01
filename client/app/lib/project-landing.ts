import type { IProjectGroup } from "@/models/project.model";

/** `ProjectOverviewRoute`'s child paths, in the order a partial grant should prefer them. */
const PROJECT_OVERVIEW_MENUS = ["environments", "people", "repositories", "settings"];

/**
 * Whether the project-overview shell will admit the viewer. A shared project whose owner granted
 * no menu redirects straight back to the console, so it reads as not openable. A missing
 * `accessPolicies` (an older API) is unknown, not "nothing granted".
 */
export const canOpenProject = (group: IProjectGroup) =>
  !group.isShared || !group.accessPolicies || group.accessPolicies.length > 0;

/** The first project-overview page the viewer may see: environments, unless a partial grant says otherwise. */
export const projectLandingMenu = (group: IProjectGroup) => {
  if (!group.isShared || !group.accessPolicies) return "environments";
  const granted = new Set(group.accessPolicies.map((policy) => policy.split("::")[0]));
  return PROJECT_OVERVIEW_MENUS.find((menu) => granted.has(menu)) ?? "environments";
};

export const projectLandingPath = (group: IProjectGroup) =>
  `/app/project/${group.tenantGroupId}/${projectLandingMenu(group)}`;
