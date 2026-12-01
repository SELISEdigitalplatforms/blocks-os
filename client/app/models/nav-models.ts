import { type LucideIcon } from "lucide-react";
import { type MenuItem } from "./menu-models";

/**
 * An embedded app's block of the sidebar. `id` is the separator that starts it, which stays
 * put when the app's display name changes, so it keys what a person saves about the block
 * (its position, their favourites in it).
 */
export type NavApp = { id: string; name: string };

/**
 * One labelled, collapsible group in the sidebar.
 *
 * Sections are derived from the flat `Menu[]` by `groupMenus`, not authored
 * directly — the flat list remains the single source of truth, because the
 * router and the project-access grant model both key off its top-level ids.
 */
export type NavSection = {
  id: string;
  /** Absent for a run of items that precedes any labelled separator. */
  label?: string;
  icon?: LucideIcon;
  defaultOpen: boolean;
  items: MenuItem[];
  /** The embedded app this section comes from, when it comes from one. */
  app?: NavApp;
};
