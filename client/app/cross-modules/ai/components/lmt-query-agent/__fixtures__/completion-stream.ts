// D4 fixture (#402, story #398): Anubis308's recorded production stream of the "Logs & Tracing"
// agent, posted on #402 and copied verbatim into completion-stream.recorded.txt (each `data:`
// line plus a blank line; the `: connected` comment kept). The recording is never edited; the
// constants below are read off it. Frames the recording lacks are built in the same shape.
import recordedStream from "./completion-stream.recorded.txt?raw";

export const recordedCompletionStream: string = recordedStream;
export const recordedQuestion = "Were there any errors in the traces in the last hour?";
export const recordedConversationId = "00000000-0000-4000-8000-000000000001";
export const recordedPreamble =
  "I'll check the traces for the last hour. First, let me find the available services.";
export const recordedAnswerSnippet = "No errors in the last hour.";
export const recordedAnswerStart = "Summary";
export const recordedAnswerEnd =
  "I can pull the slowest spans in the hour if you're looking at latency rather than errors.";
export const recordedSuggestions = [
  "Page through all 1,395 spans",
  "Check other monitored services for errors",
  "Show the slowest spans in the hour",
];
/** Statuses of the recorded tool calls, in order (the first one moves the preamble instead). */
export const recordedToolStatuses = [
  "LMT_QUERY_AGENT.STATUS_PROJECT",
  "LMT_QUERY_AGENT.STATUS_THINKING",
  "LMT_QUERY_AGENT.STATUS_TRACES",
  "LMT_QUERY_AGENT.STATUS_LOGS",
  "LMT_QUERY_AGENT.STATUS_LOGS",
];

/** One SSE block for a frame. */
export const sseBlock = (frame: object): string => `data: ${JSON.stringify(frame)}\n\n`;

/** A streamed frame in the recorded shape (`ASSISTANT_STREAMED_RESPONSE` > `streamingResponse`). */
export const streamedFrame = (type: string, extra: Record<string, unknown> = {}): string =>
  sseBlock({
    type: "ASSISTANT_STREAMED_RESPONSE",
    response: { conversationId: "c1" },
    reason: "ACTIVE",
    streamingResponse: { type, ...extra },
  });

export const conversationCreated = (conversationId = "c1"): string =>
  sseBlock({ type: "CONVERSATION_CREATED", response: { conversationId } });
export const userMessage = (): string =>
  sseBlock({ type: "USER_MESSAGE", response: { conversationId: "c1" }, reason: "ACTIVE" });
export const llmAnswer = (text: string): string => streamedFrame("LLM_ANSWER", { data: text });
export const segmentCompleted = (): string =>
  streamedFrame("ANSWER_SEGMENT_COMPLETED", { data: {} });
export const toolCallStarted = (action: string): string =>
  streamedFrame("TOOL_CALL_STARTED", {
    data: { tool_name: "Run Action", args: { action_id: `tool:9:${action}` } },
  });
export const toolCallCompleted = (): string =>
  streamedFrame("TOOL_CALL_COMPLETED", { data: { status: "completed" } });
export const tokenAnalytics = (): string => streamedFrame("TOKEN_ANALYTICS", { data: {} });
export const endOfStream = (extra: Record<string, unknown> = {}): string =>
  streamedFrame("END_OF_STREAM", extra);
export const smartSuggestions = (items: unknown[]): string =>
  streamedFrame("SMART_SUGGESTIONS", { data: items });

/** D4/D6: the usage-limit error in the blocks-agents shape, inside `streamingResponse`. */
export const usageLimitFrame = (): string =>
  streamedFrame("SERVER_ERROR", {
    error: "Unit raw usage error",
    category: "usage_limit",
    code: "placeholder-code",
  });
/** The parser also accepts the usage-limit error at the root. */
export const rootUsageLimitFrame = (): string =>
  sseBlock({
    type: "SERVER_ERROR",
    category: "usage_limit",
    code: "placeholder-code",
    error: "Unit raw usage error",
  });
