import { consoleText } from "@/pages/console/console-text";
import { LAYER_LABELS, type CommandLayer } from "./types";

/** Where the user is standing, as far as the palette needs to know. */
export type CommandScope = {
  layer: CommandLayer;
  tenantGroupId?: string;
  itemId?: string;
  /** The project in scope, for the palette's context badge. */
  projectName?: string;
  /** The environment in scope, already mapped to its display label. Dashboard layer only. */
  environmentName?: string;
};

/**
 * Where to send someone whose search matched a command that lives in another layer.
 *
 * Returns `undefined` when the layer cannot be reached by navigation alone: the dashboard is
 * entered by impersonating a tenant, not by a URL, so the palette offers its environment rows
 * for that rather than a link that would land without a token.
 */
export function layerHomePath(
  layer: CommandLayer,
  scope: CommandScope,
): { path: string; label: string } | undefined {
  if (layer === "console") return { path: "/app/console", label: LAYER_LABELS.console };
  if (layer === "project" && scope.tenantGroupId) {
    return {
      path: `/app/project/${scope.tenantGroupId}/environments`,
      get label() {
        return consoleText("PALETTE_PROJECT_OVERVIEW");
      },
    };
  }
  return undefined;
}
