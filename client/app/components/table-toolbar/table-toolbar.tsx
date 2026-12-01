import { createContext, useContext, type ReactNode } from "react";
import { cn } from "@/lib/utils";
import { createPortal } from "react-dom";

/** Route layouts supply actions without moving their permission or dialog logic. */
export const TableActionsContext = createContext<ReactNode>(null);
// undefined keeps controls inline; null reserves them until the header host mounts.
export const TableToolbarTargetContext = createContext<HTMLElement | null | undefined>(undefined);

export function TableToolbar({
  children,
  actions,
  className,
}: {
  children?: ReactNode;
  actions?: ReactNode;
  className?: string;
}) {
  const routeActions = useContext(TableActionsContext);
  const target = useContext(TableToolbarTargetContext);
  const primaryActions = actions === undefined ? routeActions : actions;
  const toolbar = (
    <div
      data-table-toolbar
      className={cn("flex w-full min-w-0 flex-wrap items-center justify-end gap-2", className)}
    >
      {children && (
        <div className="flex min-w-0 flex-1 items-center justify-end gap-2">{children}</div>
      )}
      {primaryActions && (
        <div className="flex shrink-0 items-center justify-end gap-2">{primaryActions}</div>
      )}
    </div>
  );
  if (target === null) return null;
  return target ? createPortal(toolbar, target) : toolbar;
}
