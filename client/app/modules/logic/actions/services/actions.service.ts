import { api } from "@/lib/http-client";
import { ACTIONS_ENDPOINTS } from "@/modules/logic/actions/constants/endpoint.constant";
import { IActionOption } from "@/modules/logic/actions/types/actions.type";

export class ActionsService {
  private readonly logicHttpClient = api.logic;

  /** Actions with the Workflow switch on. */
  getForWorkflow = (): Promise<IActionOption[]> => {
    return this.logicHttpClient.get(ACTIONS_ENDPOINTS.GET_FOR_WORKFLOW);
  };

  /** Actions with the Function switch on. */
  getForFunction = (): Promise<IActionOption[]> => {
    return this.logicHttpClient.get(ACTIONS_ENDPOINTS.GET_FOR_FUNCTION);
  };
}

export const actionsService = new ActionsService();
