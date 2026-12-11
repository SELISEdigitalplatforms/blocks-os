import { fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import type { DlqPage } from "@/modules/logic/function-app/types/dead-letter.types";
import { query } from "@/modules/logic/function-app/utils/query";

const DLQ = "/dlq";
const itemPath = (id: string) => `${DLQ}/${encodeURIComponent(id)}`;

/** Calls of the Failed items (dead-letter) routes of the blocks-functions user API. Replay, delete and clear need the manage right. */
export class DeadLetterService {
  /** Newest first. */
  list = async (page: number, size: number): Promise<DlqPage> => {
    const answer = await fnRequest<DlqPage | null>(`${DLQ}${query({ page, size })}`);
    return {
      items: answer?.items ?? [],
      total: answer?.total ?? 0,
      page: answer?.page ?? page,
      size: answer?.size ?? size,
      maxEntries: answer?.maxEntries ?? 0,
      keepDays: answer?.keepDays ?? 0,
    };
  };

  /** Runs the item again. 409 FN_DLQ_NOT_REPLAYABLE = its payload is not kept; 404 = already gone. */
  replay = (id: string): Promise<void> => fnRequest(`${itemPath(id)}/replay`, { method: "POST" });

  remove = (id: string): Promise<void> => fnRequest(itemPath(id), { method: "DELETE" });

  clear = (): Promise<void> => fnRequest(DLQ, { method: "DELETE" });
}

export const deadLetterService = new DeadLetterService();
