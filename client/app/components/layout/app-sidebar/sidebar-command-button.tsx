import { Search } from "lucide-react";
import { cn } from "@/lib/utils";
import { formatShortcut } from "@/pages/console/palette";
import { tStatic, useT } from "@seliseblocks/genesis-os";

type SidebarCommandButtonProps = {
  onClick: () => void;
  className?: string;
};

/**
 * Opens the command palette. A button, not an input — it never receives text — drawn as a
 * quiet search field, with the shortcut's keys as separate key caps.
 */
export function SidebarCommandButton({ onClick, className }: SidebarCommandButtonProps) {
  useT("os.project-layout");
  const keys = formatShortcut({ key: "k", mod: true });
  // One cap per key: "⌘K" on a Mac, "Ctrl+K" elsewhere.
  const caps = keys.includes("+") ? keys.split("+") : [...keys];

  return (
    <button
      type="button"
      onClick={onClick}
      className={cn(
        "group flex h-9 w-full items-center gap-2 rounded-sm bg-card px-2.5 shadow-surface-ring",
        "text-left text-[13px] text-muted-foreground transition-[box-shadow,color] duration-150",
        "hover:text-high-emphasis hover:shadow-[0_0_0_1px_hsl(var(--primary)/0.35)]",
        "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
        className,
      )}
    >
      <Search aria-hidden="true" className="h-4 w-4 shrink-0" />
      <span className="flex-1 truncate">{tStatic("os.project-layout", "SEARCH_OR_JUMP")}</span>
      <span aria-hidden="true" className="ml-auto flex shrink-0 items-center gap-0.5">
        {caps.map((cap) => (
          <kbd
            key={cap}
            className="flex h-5 min-w-5 items-center justify-center rounded-[5px] border border-border bg-surface-warm px-1 font-sans text-[11px] font-medium text-muted-foreground"
          >
            {cap}
          </kbd>
        ))}
      </span>
      <span className="sr-only">({keys})</span>
    </button>
  );
}
