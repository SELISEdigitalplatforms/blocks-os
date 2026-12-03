import type React from "react";
import { Portal as TooltipPortal } from "@radix-ui/react-tooltip";
import { Rocket } from "lucide-react";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { badgeVariants } from "@/components/ui-kits/badge/badge";
import {
  Tooltip,
  TooltipContent,
  TooltipProvider,
  TooltipTrigger,
} from "@/modules/localization/components/shared/tooltip/tooltip";
import { cn } from "@/lib/utils";

/**
 * Places the hint in a dialog footer: above the buttons below 640 px (the footer stacks in reverse),
 * start-aligned beside them from 640 px up.
 */
export const NEEDS_PUBLISH_FOOTER_CLASS =
  "order-last self-start sm:order-first sm:me-auto sm:self-center";

interface NeedsPublishHintProps {
  /** `menu` drops the border and padding so the hint fits a dropdown row. */
  variant?: "inline" | "menu";
  className?: string;
}

/**
 * "Needs publish": the action saves now, but apps see it only after "Publish Changes".
 * Rendered as a span (Badge styling) so it can sit inside dialog descriptions and menu items.
 */
export function NeedsPublishHint({
  variant = "inline",
  className,
}: Readonly<NeedsPublishHintProps>) {
  const { t } = useT("localization.shared");
  const isMenu = variant === "menu";
  const hint = (
    <TooltipProvider>
      <Tooltip>
        <TooltipTrigger asChild>
          <span
            // In a menu, focus stays with the menu item and its name stays the action's name; the
            // confirmation dialog that follows carries the announced, focusable hint.
            tabIndex={isMenu ? undefined : 0}
            aria-hidden={isMenu ? true : undefined}
            data-testid="needs-publish-hint"
            className={cn(
              badgeVariants({ variant: "outline" }),
              "inline-flex w-fit shrink-0 gap-1 whitespace-nowrap rounded-full border-warning-500/50 bg-warning-50 text-xs font-medium text-warning-800 focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-0",
              isMenu && "border-0 px-1.5 py-0",
              className,
            )}
          >
            <Rocket className="h-3 w-3" aria-hidden="true" />
            {t("PUBLISH_IMPACT.NEEDS_PUBLISH")}
          </span>
        </TooltipTrigger>
        {/* Portalled: the hint may sit inside a <p> (dialog description), which can't hold the tooltip's div. */}
        <TooltipPortal>
          <TooltipContent className="z-[60] max-w-xs text-xs">
            {t("PUBLISH_IMPACT.HINT_TOOLTIP")}
          </TooltipContent>
        </TooltipPortal>
      </Tooltip>
    </TooltipProvider>
  );
  // In a menu row the hint trails the label, at the row's inline end.
  return isMenu ? <span className="ms-auto flex ps-3">{hint}</span> : hint;
}

/**
 * A confirmation dialog's question with the hint under it, for a dialog description (a <p>). The
 * question keeps its own element, so its text can still be found on its own.
 */
export function WithNeedsPublishHint({ children }: Readonly<{ children: React.ReactNode }>) {
  return (
    <>
      <span>{children}</span>
      <span className="mt-2 flex">
        <NeedsPublishHint />
      </span>
    </>
  );
}
