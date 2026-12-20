import { TriangleAlert } from "lucide-react";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui-kits/tooltip/tooltip";
import { useFunctionStepWarning } from "@/modules/logic/workflow/hooks/use-function-step-warnings";

/** A warning mark on a function step that will (or may) be refused; the tooltip says why. Nothing when all is well. */
export const FunctionStepWarningBadge = ({ nodeId }: Readonly<{ nodeId: string }>) => {
  const warning = useFunctionStepWarning(nodeId);
  if (!warning) return null;
  return (
    <Tooltip>
      <TooltipTrigger asChild>
        <button
          type="button"
          aria-label={warning}
          className="absolute -right-2 -top-2 z-10 flex h-6 w-6 items-center justify-center rounded-full border border-warning-300 bg-background shadow-xs"
          onClick={(e) => e.stopPropagation()}
        >
          <TriangleAlert className="h-3.5 w-3.5 text-warning-800" />
        </button>
      </TooltipTrigger>
      <TooltipContent className="max-w-xs">
        <p>{warning}</p>
      </TooltipContent>
    </Tooltip>
  );
};
