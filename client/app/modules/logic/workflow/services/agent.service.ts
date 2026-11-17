import { externalClient } from "@/lib/http-client";
import { AI_ENDPOINTS } from "@/modules/logic/workflow/constants/agents.endpoint.constant";
import {
  IGetAgentsPayload,
  IGetAgentsResponse,
} from "@/modules/logic/workflow/types/agent.service.type";

export class AgentService {
  private readonly AgentHttpClient = externalClient("agents");
  getAgents(payload: IGetAgentsPayload): Promise<IGetAgentsResponse> {
    return this.AgentHttpClient.post(
      AI_ENDPOINTS.AGENT_QUERIES,
      payload
    );
  }
}

export const agentService = new AgentService();
