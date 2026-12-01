import { useLocation } from "react-router";
import { type CommandLayer } from "./types";

/**
 * The console shell's routes, as declared in the router. Everything else directly under
 * `/app/` is an `:itemId` and therefore the dashboard shell — matching `DashboardRoute`,
 * which treats any unrecognised first segment as an environment id.
 */
const CONSOLE_SEGMENTS = new Set([
  "console",
  "profile",
  "create-project",
  "data-migration",
  "callback",
]);

/** Derives the layer from a pathname. Exported for the tests, which have no router. */
export function layerForPath(pathname: string): CommandLayer {
  const segments = pathname.split("/").filter(Boolean);
  // `/app` alone redirects to the console.
  if (segments[0] !== "app" || segments.length < 2) return "console";

  const scope = segments[1] as string;
  if (scope === "project") return "project";
  if (CONSOLE_SEGMENTS.has(scope)) return "console";
  return "dashboard";
}

export function useCommandLayer(): CommandLayer {
  return layerForPath(useLocation().pathname);
}
