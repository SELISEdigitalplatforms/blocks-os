import type { CommandLayer } from "./types";

/**
 * Example queries the palette's empty search types out, per layer. Each should match a row a
 * host offers there; a host with other commands passes its own as `typewriterHints`.
 */
export const DEFAULT_TYPEWRITER_HINTS: Record<CommandLayer, string[]> = {
  console: ["create project", "production"],
  project: ["invite people", "new environment", "add repository"],
  dashboard: ["invite user", "add domain", "create secret"],
};
