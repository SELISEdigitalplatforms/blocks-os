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
       * The console menu (feature) this entry belongs to (SPEC37 Appendix A). A member sees the
       * entry only while holding an operation of it. Overview and AI Credits have none.
       */
      feature?: string;
    }
  | {
      type: "separator";
      id: string;
    };
