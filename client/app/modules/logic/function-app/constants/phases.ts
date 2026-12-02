import type { MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";

/** i18n keys of the middleware phases. */
export const PHASE_KEYS: Record<MiddlewarePhase, string> = {
  before: "PHASES.BEFORE",
  after: "PHASES.AFTER",
  error: "PHASES.ERROR",
};
