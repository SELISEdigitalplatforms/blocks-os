import { useT } from "@seliseblocks/genesis-os";
import { Badge } from "@/components/ui-kits/badge/badge";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { PHASE_KEYS } from "@/modules/logic/function-app/components/new-file-dialog/new-file-dialog";
import type { MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";

const VARIANT: Record<MiddlewarePhase, "info" | "success" | "error"> = { before: "info", after: "success", error: "error" };

/** The phases of a middleware as small badges. */
export const PhaseBadges = ({ phases }: { phases: readonly MiddlewarePhase[] }) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <span className="flex flex-wrap gap-1">
      {phases.map((phase) => (
        <Badge key={phase} variant={VARIANT[phase]} className="rounded-md px-1.5 py-0 text-[11px]">
          {t(PHASE_KEYS[phase])}
        </Badge>
      ))}
    </span>
  );
};
