import { consoleText } from "@/pages/console/console-text";
import { type ReactNode } from "react";
import { AlertTriangle, ChevronRight } from "lucide-react";
import { CommandItem } from "./command";
import { Button } from "@/components/ui-kits/button/button";
import { type PickerTarget } from "./types";

/**
 * Shared row styling, so command rows and picker rows read as one list. Rows carry no fill of
 * their own when selected — the palette's single `SelectionHighlight` glides behind whichever
 * row is selected — so `data-[selected]` only overrides the ui-kit's own `bg-accent` here.
 */
export const ROW_CLASS =
  "group gap-3 rounded-sm px-3 py-2 cursor-pointer data-[selected='true']:bg-transparent data-[selected='true']:text-foreground";

/** Primary icons become more distinct when the row is selected. */
export const ROW_ICON_CLASS =
  "h-4 w-4 shrink-0 text-primary/75 transition-colors duration-150 group-data-[selected=true]:text-primary";

/** Keycap for row shortcuts and the palette's own key hints. */
export const KBD_CLASS =
  "inline-flex h-5 min-w-[20px] items-center justify-center rounded-[5px] bg-primary/[0.07] px-1.5 font-mono text-[10px] font-medium text-primary";

/** The arrow on rows that open another step; leans forward a touch on the selected row. */
export const ROW_ARROW_CLASS =
  "h-4 w-4 text-muted-foreground transition-[transform,color] duration-200 ease-[cubic-bezier(0.23,1,0.32,1)] group-data-[selected=true]:text-primary group-data-[selected=true]:translate-x-0.5 motion-reduce:transition-none";

/**
 * One selectable target inside a picker step.
 *
 * Rendered as a `CommandItem` so the palette's single search box filters picker rows exactly
 * as it filters commands — there is no second input to focus, and no per-flow search state.
 */
export function PickerRow({
  target,
  onPick,
  trailing,
}: {
  target: PickerTarget;
  onPick: (target: PickerTarget) => void;
  trailing?: ReactNode;
}) {
  return (
    <CommandItem
      key={target.id}
      // Same split as the command rows: the name carries the score, the rest is a keyword.
      value={target.name}
      keywords={target.desc ? [target.desc] : undefined}
      onSelect={() => onPick(target)}
      className={ROW_CLASS}
    >
      <span className="flex min-w-0 flex-col gap-0.5">
        <span className="truncate text-sm text-high-emphasis">{target.name}</span>
        {target.desc ? (
          <span className="truncate text-xs text-muted-foreground">{target.desc}</span>
        ) : null}
      </span>
      <span className="ml-auto flex shrink-0 items-center gap-2 pl-2">
        {trailing}
        {/* Every pick opens the confirm step, so each row leads somewhere. */}
        <ChevronRight aria-hidden data-slot="row-arrow" className={ROW_ARROW_CLASS} />
      </span>
    </CommandItem>
  );
}

/** Skeleton rows, so a slow list does not read as an empty one. */
export function PickerLoading() {
  return (
    <div className="flex flex-col gap-1.5 p-1" aria-label={consoleText("PALETTE_LOADING")}>
      {["a", "b", "c"].map((key) => (
        <div key={key} className="h-12 animate-pulse rounded-sm bg-muted/60" />
      ))}
    </div>
  );
}

export function PickerEmpty({ message }: { message: string }) {
  return <div className="py-10 text-center text-sm text-muted-foreground">{message}</div>;
}

/**
 * The confirm step every destructive flow ends on.
 *
 * Deliberately outside the `Command` tree: cmdk owns Enter and the arrow keys for list
 * navigation, and a confirm that could be triggered by the same Enter that selected the
 * target would make a destructive action one keystroke deep. Here Enter belongs to the
 * focused button, and the cancel is what gets focus first.
 */
export function ConfirmStep({
  title,
  body,
  confirmLabel,
  onConfirm,
  onCancel,
  isPending,
  destructive = true,
  disabled = false,
}: {
  title: string;
  body: ReactNode;
  confirmLabel: string;
  onConfirm: () => void;
  onCancel: () => void;
  isPending?: boolean;
  destructive?: boolean;
  disabled?: boolean;
}) {
  return (
    <>
      <div className="flex gap-4 px-5 py-6">
        {destructive && (
          <span className="inline-flex h-8 w-8 shrink-0 items-center justify-center rounded-full bg-destructive/10 text-destructive">
            <AlertTriangle className="h-4 w-4" aria-hidden="true" />
          </span>
        )}
        <div className="flex min-w-0 flex-col gap-1.5 pt-0.5">
          <h2 className="text-sm font-semibold text-high-emphasis">{title}</h2>
          <div className="text-sm leading-relaxed text-muted-foreground">{body}</div>
        </div>
      </div>
      {/* Sits in the same strip as the palette's keyboard hints, so the confirm reads as the
          command screen's action bar rather than as a dialog stacked on top of it. */}
      <div className="flex items-center justify-end gap-2 border-t border-border px-5 py-3">
        <Button type="button" variant="outline" size="sm" onClick={onCancel} autoFocus>
          {consoleText("PALETTE_CANCEL")}
        </Button>
        <Button
          type="button"
          size="sm"
          variant={destructive ? "destructive" : "default"}
          onClick={onConfirm}
          disabled={isPending || disabled}
        >
          {isPending ? consoleText("PALETTE_WORKING") : confirmLabel}
        </Button>
      </div>
    </>
  );
}
