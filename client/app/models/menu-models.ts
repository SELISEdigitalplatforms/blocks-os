import { type LucideIcon } from "lucide-react";

export type Menu =
  | {
      type: "menu";
      id: string;
      name: string;
      path: string;
      icon?: LucideIcon;
      children?: Menu[];
      disabled?: boolean;
      badge?: "alpha" | "beta" | "new";
      desc?: string;
      /**
       * What the command palette calls this page, where `name` only reads right under its
       * sidebar heading — "Settings" inside Identity & Access. Also the palette group its
       * related commands collect under. Defaults to `name`.
       */
      paletteName?: string;
    }
  | {
      type: "separator";
      id: string;
      /**
       * When set, this separator opens a labelled, collapsible nav group that runs
       * until the next separator. Optional so the shape stays assignable to the
       * vendored `Menu` type, whose chrome ignores these fields entirely.
       */
      label?: string;
      icon?: LucideIcon;
      /** Whether the group starts expanded. Defaults to true. */
      defaultOpen?: boolean;
      /**
       * Starts one embedded app's block of the sidebar ("Agent", "OS"), shown as a heading
       * above it. Sections after it belong to that app until a separator names another.
       */
      app?: string;
    };

/** A `Menu` narrowed to the navigable variant. */
export type MenuItem = Extract<Menu, { type: "menu" }>;
