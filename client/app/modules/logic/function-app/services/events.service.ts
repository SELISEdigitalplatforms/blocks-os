import { fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import type { IEventFilter, IEventPage, IEventTimeline } from "@/modules/logic/function-app/types/events.types";
import { query } from "@/modules/logic/function-app/utils/query";

const EVENTS = "/events";
const eventPath = (id: string) => `${EVENTS}/${encodeURIComponent(id)}`;
const EMPTY_COUNTS = { queued: 0, running: 0, delayed: 0, waiting: 0 };

/** Calls of the Events routes of the blocks-functions user API. Run again, delete and clear need the manage right. */
export class EventsService {
  /** Newest activity first; the last 7 days. */
  list = async (filter: IEventFilter, page: number, size: number): Promise<IEventPage> => {
    const answer = await fnRequest<IEventPage | null>(`${EVENTS}${query({ status: filter.status || null, functionId: filter.functionId || null, page, size })}`);
    return {
      items: answer?.items ?? [],
      total: answer?.total ?? 0,
      page: answer?.page ?? page,
      size: answer?.size ?? size,
      failed: answer?.failed ?? 0,
      counts: answer?.counts ?? EMPTY_COUNTS,
      keepDays: answer?.keepDays ?? 0,
    };
  };

  get = (id: string): Promise<IEventTimeline> => fnRequest<IEventTimeline>(eventPath(id));

  /** 409: input not kept (FN_EVENT_NOT_REPLAYABLE), already ran (FN_EVENT_DONE), already run again (FN_EVENT_NOT_FAILED); 404: gone. */
  replay = (id: string): Promise<void> => fnRequest(`${eventPath(id)}/replay`, { method: "POST" });

  remove = (id: string): Promise<void> => fnRequest(eventPath(id), { method: "DELETE" });

  clearFailed = (): Promise<void> => fnRequest(`${EVENTS}${query({ status: "failed" })}`, { method: "DELETE" });
}

export const eventsService = new EventsService();
