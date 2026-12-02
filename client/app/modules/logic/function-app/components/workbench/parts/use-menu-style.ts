import type { CSSProperties } from "react";
import { themeCssVars } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchTheme } from "@/modules/logic/function-app/components/workbench/state/use-workbench-theme";
import "@/modules/logic/function-app/components/workbench/workbench.css";

/**
 * Props for an OS dropdown menu's content inside the workbench: the menu renders outside the workbench, so it gets the
 * workbench theme colors on `style` and the VS Code menu look from `.wb-menu`.
 */
export const useWorkbenchMenuStyle = () => {
  const { theme } = useWorkbenchTheme();
  return { className: "wb-menu", style: themeCssVars(theme) as CSSProperties };
};
