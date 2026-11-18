import { projectService } from "@/services/project.service";
import { showErrorToast } from "@/hooks/use-toast";
import { AppLoadingSpinner } from "@seliseblocks/genesis-os/components";
import { tStatic } from "@seliseblocks/genesis-os/i18n";
import { useProjectStore } from "@seliseblocks/genesis-os/store";
import { useEffect } from "react";
import { useLocation, useNavigate, useParams } from "react-router";

/** Where an old URL goes when it cannot be resolved: the console home (the project list). */
export const CONSOLE_HOME = "/app/console";

type EnvironmentLookup = (itemId: string) => Promise<boolean>;

const GROUP_PAGE_SIZE = 100;
/** A safety stop; 100 pages of 100 project groups is far past any account. */
const MAX_GROUP_PAGES = 100;

/**
 * The environment is known from the project store, or else from the project list the API returns, paged
 * until the environment turns up or a page comes back short.
 */
const environmentExists: EnvironmentLookup = async (itemId) => {
  if (useProjectStore.getState().projects.some((project) => project.itemId === itemId)) return true;
  for (let page = 0; page < MAX_GROUP_PAGES; page++) {
    const groups = await projectService.getProjects(page, GROUP_PAGE_SIZE);
    if (groups.some((group) => group.projects.some((project) => project.itemId === itemId))) return true;
    if (groups.length < GROUP_PAGE_SIZE) return false;
  }
  return false;
};

const encodePath = (rest: string) =>
  rest
    .split("/")
    .filter(Boolean)
    .map(encodeURIComponent)
    .join("/");

/**
 * The path an old console's `/app/:itemId/<rest>` has in the merged console. Data and localization kept their
 * paths (the merged router spreads them under `:itemId`), logic's will be spread the same way (Task 24), and
 * monitor lives under `monitor/` because its `dashboard` would collide with os's.
 */
const newEnvironmentPath = (area: string, itemId: string, rest: string): string | null => {
  const base = `/app/${encodeURIComponent(itemId)}`;
  const path = encodePath(rest);
  switch (area) {
    case "data":
    case "localization":
      return path ? `${base}/${path}` : base;
    case "logic":
      // Logic's own profile page is the console profile page here.
      if (path === "profile") return "/app/profile";
      return path ? `${base}/${path}` : base;
    case "monitor":
      // The monitor index renders its dashboard, so an old console home lands there.
      return `${base}/monitor/${path || "dashboard"}`;
    default:
      return null;
  }
};

/**
 * Maps an old console URL (`<old-console-host>/app/:itemId/<rest>` of the data, logic, localization or monitor
 * console) to its path in the merged console, keeping the query string and the hash. An unknown area or
 * environment gives the console home. Rejects when the environment lookup itself fails.
 */
export async function resolveOldConsoleUrl(
  area: string,
  itemId: string,
  rest: string,
  search: string,
  hash: string,
  lookup: EnvironmentLookup = environmentExists,
): Promise<string> {
  const target = newEnvironmentPath(area, itemId, rest);
  if (!target || !(await lookup(itemId))) return CONSOLE_HOME;
  const query = search && !search.startsWith("?") ? `?${search}` : search;
  const fragment = hash && !hash.startsWith("#") ? `#${hash}` : hash;
  return `${target}${query}${fragment}`;
}

/** Route element for `/app/go/:area/:itemId/*`: forwards an old console URL to its new place. */
export function GoRoute() {
  const { area = "", itemId = "", "*": rest = "" } = useParams();
  const { search, hash } = useLocation();
  const navigate = useNavigate();

  useEffect(() => {
    let cancelled = false;
    const tell = () =>
      showErrorToast({ errors: tStatic("os.shared", "GO_ROUTE.LINK_COULD_NOT_BE_OPENED") });
    resolveOldConsoleUrl(area, itemId, rest, search, hash)
      .then((target) => {
        if (cancelled) return;
        if (target === CONSOLE_HOME) tell();
        navigate(target, { replace: true });
      })
      .catch(() => {
        if (cancelled) return;
        tell();
        navigate(CONSOLE_HOME, { replace: true });
      });
    return () => {
      cancelled = true;
    };
  }, [area, itemId, rest, search, hash, navigate]);

  return <AppLoadingSpinner />;
}
