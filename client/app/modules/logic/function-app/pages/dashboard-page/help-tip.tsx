import { Info } from "lucide-react";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";

/** A small (i) next to a metric name: what the number means, on hover or keyboard focus. */
export const HelpTip = ({ text }: Readonly<{ text: string }>) => (
  <Tooltip>
    <TooltipTrigger asChild>
      <button
        type="button"
        aria-label={text}
        className="inline-flex h-4 w-4 shrink-0 items-center justify-center rounded-full text-low-emphasis hover:text-high-emphasis focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-ring"
      >
        <Info className="h-3.5 w-3.5" aria-hidden="true" />
      </button>
    </TooltipTrigger>
    <TooltipContent className="max-w-72">
      <p>{text}</p>
    </TooltipContent>
  </Tooltip>
);

/** A metric or card title with its help. */
export const TitleWithHelp = ({ title, help, className }: Readonly<{ title: string; help: string; className?: string }>) => (
  <span className={className ?? "flex items-center gap-1.5 text-base font-semibold"}>
    <span>{title}</span>
    <HelpTip text={help} />
  </span>
);
