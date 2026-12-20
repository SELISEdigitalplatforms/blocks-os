import { FnServiceError, fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import type { IInboxOverview } from "@/modules/logic/function-app/types/inbox.types";
import { query } from "@/modules/logic/function-app/utils/query";

const INBOX = "/inbox";
const part = (value: string) => encodeURIComponent(value);

/**
 * Calls of the Inbox routes of the blocks-functions user API (the console calls the service itself, like Events).
 * The actions need the manage right; an item that is gone answers 404 (the caller refreshes).
 */
export class InboxService {
  /** An empty answer is a broken one (the numbers would be made up), so it is an error. */
  overview = async (functionId: string): Promise<IInboxOverview> => {
    const answer = await fnRequest<IInboxOverview | null>(`${INBOX}${query({ functionId })}`);
    if (!answer?.counts) throw new FnServiceError(502, null, "Empty answer");
    return answer;
  };

  resumeParked = (eventId: string): Promise<void> => fnRequest(`${INBOX}/parked/${part(eventId)}/resume`, { method: "POST" });

  deleteParked = (eventId: string): Promise<void> => fnRequest(`${INBOX}/parked/${part(eventId)}`, { method: "DELETE" });

  retryDeadSend = (id: string): Promise<void> => fnRequest(`${INBOX}/dead-sends/${part(id)}/retry`, { method: "POST" });

  deleteDeadSend = (id: string): Promise<void> => fnRequest(`${INBOX}/dead-sends/${part(id)}`, { method: "DELETE" });
}

export const inboxService = new InboxService();
