import { tStatic } from "@seliseblocks/genesis-os";

const LOGIC_FUNCTIONS_MODULE = "logic.functions";

export const FUNCTION_STATUS_LABELS: Record<string, string> = {
  get Draft() { return tStatic(LOGIC_FUNCTIONS_MODULE, "LIMITS_CONSTANT.DRAFT"); },
  get Live() { return tStatic(LOGIC_FUNCTIONS_MODULE, "LIMITS_CONSTANT.LIVE"); },
  get Paused() { return tStatic(LOGIC_FUNCTIONS_MODULE, "LIMITS_CONSTANT.PAUSED"); },
};
