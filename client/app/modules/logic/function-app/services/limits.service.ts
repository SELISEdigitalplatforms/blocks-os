import { FN_SERVICE_PATHS as P } from "@/modules/logic/function-app/constants/function-app.constant";
import { fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import type { IProjectLimits } from "@/modules/logic/function-app/types/limits.types";

/** The plan and limits of the selected project (Function BE `/api/fn/manage/limits`, read right). */
export const limitsService = {
  getLimits: () => fnRequest<IProjectLimits>(P.LIMITS),
};
