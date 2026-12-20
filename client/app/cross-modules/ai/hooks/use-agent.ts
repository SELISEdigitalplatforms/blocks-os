import { agentService } from "@blocks-ai/services/agent.service";
import { ICancelPayload, ICompletionPayload } from "@blocks-ai/types/agent.service.type";

// Module-level, so the panel's callbacks keep stable references across renders.
const streamCompletion = (payload: ICompletionPayload, signal: AbortSignal) =>
  agentService.completionSSE(payload, signal);
const cancel = (payload: ICancelPayload) => agentService.cancel(payload);

export const useLmtAgentCompletion = () => ({ streamCompletion, cancel });
