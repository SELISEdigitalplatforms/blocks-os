"use client";

import { useId, useRef } from "react";
import { MoreHorizontal, Pencil, Trash2 } from "lucide-react";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { useCan } from "@/lib/feature-access/feature-access-context";

/** Whether a row's Edit and Delete can be used, and why not when they can't. */
export type RowWriteState = { edit: boolean; delete: boolean; reason?: string };

export type RowActions = {
  getState: (row: Record<string, unknown>) => RowWriteState;
  /** `trigger` is the row's "⋯" button, where focus returns when the drawer closes. */
  onEdit: (row: Record<string, unknown>, index: number, trigger: HTMLElement | null) => void;
  onDelete: (row: Record<string, unknown>, index: number, trigger: HTMLElement | null) => void;
};

/** The row's ItemId on its trigger, so focus can find the row's "⋯" again after the list reloads. */
function rowMenuItemId(row: Record<string, unknown>): string | undefined {
  const id = row.ItemId;
  return typeof id === "string" || typeof id === "number" ? String(id) : undefined;
}

type RecordRowMenuProps = {
  row: Record<string, unknown>;
  index: number;
  actions: RowActions;
};

/** The "⋯" menu of one Data tab record: Edit and Delete, disabled with a reason line when they can't be used. */
export function RecordRowMenu({ row, index, actions }: Readonly<RecordRowMenuProps>) {
  const { t } = useT("data.gateway.schema");
  const triggerRef = useRef<HTMLButtonElement>(null);
  const reasonId = useId();
  const state = actions.getState(row);
  const describedBy = state.reason ? reasonId : undefined;
  // Editing and deleting a record need `data-gateway::change-records` (SPEC37 Appendix B).
  const canChangeRecords = useCan()("data-gateway", "change-records");
  if (!canChangeRecords) return null;

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <button
          ref={triggerRef}
          type="button"
          data-row-menu-item-id={rowMenuItemId(row)}
          aria-label={t("RECORD_ROW_MENU.ACTIONS_FOR_ROW", { row: index + 1 })}
          className="inline-flex h-7 w-7 shrink-0 items-center justify-center rounded-md text-muted-foreground hover:bg-muted hover:text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-primary"
        >
          <MoreHorizontal className="h-4 w-4" aria-hidden="true" />
        </button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="start" className="max-w-xs">
        <DropdownMenuItem
          className="cursor-pointer"
          disabled={!state.edit}
          aria-describedby={state.edit ? undefined : describedBy}
          onSelect={() => actions.onEdit(row, index, triggerRef.current)}
        >
          <Pencil className="mr-2 h-4 w-4" aria-hidden="true" />
          <span>{t("common:EDIT")}</span>
        </DropdownMenuItem>
        <DropdownMenuItem
          className="cursor-pointer text-destructive focus:text-destructive"
          disabled={!state.delete}
          aria-describedby={state.delete ? undefined : describedBy}
          onSelect={() => actions.onDelete(row, index, triggerRef.current)}
        >
          <Trash2 className="mr-2 h-4 w-4" aria-hidden="true" />
          <span>{t("common:DELETE")}</span>
        </DropdownMenuItem>
        {state.reason && (
          <p id={reasonId} className="max-w-xs px-2 py-1.5 text-xs text-muted-foreground">
            {state.reason}
          </p>
        )}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
