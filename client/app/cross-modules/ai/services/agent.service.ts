import { http } from "@/lib/http/http-client";
import { getRuntimeEnv } from "@/lib/runtime-env";
import { AI_ENDPOINTS } from "@blocks-ai/constants/endpoint.constant";
import {
  ICancelPayload,
  ICancelResponse,
  ICompletionPayload,
} from "@blocks-ai/types/agent.service.type";

const agentsUrl = (path: string) => `${getRuntimeEnv("BLOCKS_AGENTS_BASE_URL")}/api${path}`;

class AgentService {
  async completionSSE(
    payload: ICompletionPayload,
    signal: AbortSignal,
  ): Promise<ReadableStream<Uint8Array>> {
    return await http.stream(
      agentsUrl(AI_ENDPOINTS.AGENT_COMPLETION),
      payload,
      { Accept: "text/event-stream" },
      { absoluteUrl: true, signal },
    );
  }

  async cancel(payload: ICancelPayload): Promise<ICancelResponse> {
    return await http.post<ICancelResponse>(
      agentsUrl(AI_ENDPOINTS.AGENT_CANCEL),
      payload,
      undefined,
      {
        absoluteUrl: true,
      },
    );
  }
}

export const agentService = new AgentService();
