/** One Server-Sent Event: its name (`message` when the server gave none), its data lines joined and its `id` (when sent). */
export interface ISseEvent {
  event: string;
  data: string;
  /** The event's `id:` field; send it back as `Last-Event-ID` to resume after this event. */
  id?: string;
}

/**
 * Reads a `text/event-stream` body as events, in order, as they arrive. `EventSource` cannot be
 * used for a run's stream: it only sends GET and cannot carry the console's headers.
 *
 * Follows the SSE rules the server writes to: `data:` lines of one event are joined with `\n`,
 * `event:` names it, `id:` gives its id, a blank line ends it, a `:` line is a comment, and one optional space after
 * the colon is dropped. Bytes are decoded as a stream, so a character split across two reads
 * survives. An event the body ends in the middle of is not delivered.
 */
/** The event being read: its name, id and data lines so far. */
interface IPendingEvent {
  event: string;
  id?: string;
  data: string[];
}

const emptyEvent = (): IPendingEvent => ({ event: "", data: [] });

/** One field line (`name: value`, one optional space after the colon dropped) added to the event being read. */
const addField = (pending: IPendingEvent, line: string) => {
  const colon = line.indexOf(":");
  const field = colon < 0 ? line : line.slice(0, colon);
  const raw = colon < 0 ? "" : line.slice(colon + 1);
  const value = raw.startsWith(" ") ? raw.slice(1) : raw;
  if (field === "data") pending.data.push(value);
  else if (field === "event") pending.event = value;
  else if (field === "id" && !value.includes("\0")) pending.id = value;
};

/** The finished event of a blank line; none when it had no data. */
const finish = (pending: IPendingEvent): ISseEvent | null =>
  pending.data.length > 0
    ? { event: pending.event || "message", data: pending.data.join("\n"), ...(pending.id === undefined ? {} : { id: pending.id }) }
    : null;

export async function* readSse(body: ReadableStream<Uint8Array>): AsyncGenerator<ISseEvent> {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  let pending = emptyEvent();

  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) return;
      buffer += decoder.decode(value, { stream: true });

      let newline = buffer.indexOf("\n");
      while (newline >= 0) {
        const line = buffer.slice(0, newline).replace(/\r$/, "");
        buffer = buffer.slice(newline + 1);
        newline = buffer.indexOf("\n");

        if (line === "") {
          const event = finish(pending);
          if (event) yield event;
          pending = emptyEvent();
        } else if (!line.startsWith(":")) {
          addField(pending, line);
        }
      }
    }
  } finally {
    reader.releaseLock();
  }
}
