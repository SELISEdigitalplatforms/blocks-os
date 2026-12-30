import { z } from "zod";
import { tStatic } from "@seliseblocks/genesis-os";
import { LMT_AGENT_ID } from "@blocks-ai/constants/agent.constant";
import { ICompletionFrame, ICompletionPayload } from "@blocks-ai/types/agent.service.type";
import { frameType } from "@blocks-ai/shared/utils/parse-completion-sse";

export const createLmtQueryAgentSchema = () =>
  z.object({
    query: z
      .string()
      .trim()
      .nonempty({ message: tStatic("os.ai", "UTILS.QUERY_IS_REQUIRED") })
      .max(500, { message: tStatic("os.ai", "UTILS.QUERY_MUST_NOT_EXCEED_500") }),
  });
export type LmtQueryAgentForm = z.infer<ReturnType<typeof createLmtQueryAgentSchema>>;

export const lmtQueryAgentFormDefaultValue: LmtQueryAgentForm = {
  query: "",
};

export const generateMessageId = (type: string): string => {
  return `${type}-${Date.now()}-${Math.random().toString(36).substr(2, 9)}`;
};

export const getTimestampOrNow = (timestamp: unknown): string => {
  return typeof timestamp === "string" ? timestamp : new Date().toISOString();
};

export const isValidJSON = (str: string): boolean => {
  try {
    const parsed = JSON.parse(str);
    return typeof parsed === "object" && parsed !== null;
  } catch {
    return false;
  }
};

export const formatJSON = (str: string): string => {
  try {
    return JSON.stringify(JSON.parse(str), null, 2);
  } catch {
    return str;
  }
};

export const LMT_STATUS_KEYS = {
  THINKING: "LMT_QUERY_AGENT.STATUS_THINKING",
  PROJECT: "LMT_QUERY_AGENT.STATUS_PROJECT",
  SERVICES: "LMT_QUERY_AGENT.STATUS_SERVICES",
  TRACES: "LMT_QUERY_AGENT.STATUS_TRACES",
  LOGS: "LMT_QUERY_AGENT.STATUS_LOGS",
  ANALYTICS: "LMT_QUERY_AGENT.STATUS_ANALYTICS",
  ANALYSING: "LMT_QUERY_AGENT.STATUS_ANALYSING",
} as const;

const ACTION_STATUS = new Map<string, string>([
  ["Project_Gets", LMT_STATUS_KEYS.PROJECT],
  ["GetBlocksServices", LMT_STATUS_KEYS.SERVICES],
  ["GetTraces", LMT_STATUS_KEYS.TRACES],
  ["GetTrace", LMT_STATUS_KEYS.TRACES],
  ["GetLogs", LMT_STATUS_KEYS.LOGS],
  ["GetLogsByDate", LMT_STATUS_KEYS.LOGS],
  ["GetOperationalAnalytics", LMT_STATUS_KEYS.ANALYTICS],
  ["GetServiceAnalytics", LMT_STATUS_KEYS.ANALYTICS],
  ["execute", LMT_STATUS_KEYS.ANALYSING],
]);

/** The `os.ai` key of the status line for a tool call (spec §6.4). */
export const statusForAction = (action?: string, stepName?: string): string => {
  const mapped = action === undefined ? undefined : ACTION_STATUS.get(action);
  if (mapped) return mapped;
  if (stepName === "Run Command") return LMT_STATUS_KEYS.ANALYSING;
  return LMT_STATUS_KEYS.THINKING;
};

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

const asString = (value: unknown): string | undefined =>
  typeof value === "string" ? value : undefined;

const conversationIdOf = (frame: ICompletionFrame): string | undefined =>
  asString(frame.response?.conversationId) ??
  asString(frame.response?.id) ??
  asString(frame.conversationId);

/** `args.action_id` is `tool:<toolId>:<Action>`; without it the tool's own name is used. */
const toolActionOf = (data: Record<string, unknown>): string | undefined => {
  const actionId = isRecord(data.args) ? asString(data.args.action_id) : undefined;
  if (actionId !== undefined) return actionId.slice(actionId.lastIndexOf(":") + 1);
  return asString(data.tool_name);
};

const stepNameOf = (data: Record<string, unknown>): string | undefined => {
  const step = data.step;
  if (!isRecord(step) || !isRecord(step.params)) return undefined;
  return asString(step.params.name);
};

const USAGE_LIMIT = "usage_limit";

const isUsageLimit = (frame: ICompletionFrame): boolean => {
  const data = frame.streamingResponse?.data;
  return [
    frame.category,
    frame.streamingResponse?.category,
    isRecord(data) ? data.category : undefined,
    frame.response?.category,
  ].includes(USAGE_LIMIT);
};

const MAX_SUGGESTIONS = 3;

const suggestionsOf = (data: unknown): string[] =>
  Array.isArray(data)
    ? data
        .filter((item): item is string => typeof item === "string")
        .map((item) => item.trim())
        .filter((item) => item !== "")
        .slice(0, MAX_SUGGESTIONS)
    : [];

/** What one completion frame asks the panel to do (spec §6.2). */
export type CompletionAction =
  | { kind: "conversation"; conversationId?: string }
  | { kind: "thinking" }
  | { kind: "text"; text: string }
  | { kind: "segmentEnd" }
  | { kind: "tool"; statusKey: string }
  | { kind: "end" }
  | { kind: "actionNeeded" }
  | { kind: "suggestions"; suggestions: string[] }
  | { kind: "cancelled" }
  | { kind: "error"; usageLimit: boolean }
  | { kind: "ignore" };

const IGNORE: CompletionAction = { kind: "ignore" };

const CANCEL_TYPES = new Set(["STREAM_CANCELLED", "QUEUED_REQUEST_CANCELLED", "STEER_CANCELLED"]);
const ACTION_NEEDED_TYPES = new Set(["APPROVAL_REQUIRED", "AUTH_REQUIRED", "CONFIRM_REQUIRED"]);

const mapToolCall = (data: unknown): CompletionAction => {
  if (!isRecord(data)) return { kind: "tool", statusKey: statusForAction() };
  return { kind: "tool", statusKey: statusForAction(toolActionOf(data), stepNameOf(data)) };
};

/**
 * Only a non-empty string `streamingResponse.reason` marks a turn paused for a person (D5). The
 * root `reason` is "ACTIVE" on every recorded frame, including a normal end, so it is never read.
 */
const mapEndOfStream = (frame: ICompletionFrame): CompletionAction => {
  const reason = frame.streamingResponse?.reason;
  return typeof reason === "string" && reason !== "" ? { kind: "actionNeeded" } : { kind: "end" };
};

const FRAME_MAPPERS: Record<string, (frame: ICompletionFrame) => CompletionAction> = {
  CONVERSATION_CREATED: (frame) => ({
    kind: "conversation",
    conversationId: conversationIdOf(frame),
  }),
  USER_MESSAGE: () => ({ kind: "thinking" }),
  LLM_ANSWER: (frame) => {
    const text = frame.streamingResponse?.data;
    return typeof text === "string" ? { kind: "text", text } : IGNORE;
  },
  ANSWER_SEGMENT_COMPLETED: () => ({ kind: "segmentEnd" }),
  TOOL_CALL_STARTED: (frame) => mapToolCall(frame.streamingResponse?.data),
  END_OF_STREAM: mapEndOfStream,
  SMART_SUGGESTIONS: (frame) => ({
    kind: "suggestions",
    suggestions: suggestionsOf(frame.streamingResponse?.data),
  }),
  SERVER_ERROR: (frame) => ({ kind: "error", usageLimit: isUsageLimit(frame) }),
};

export const mapCompletionFrame = (frame: ICompletionFrame): CompletionAction => {
  const type = frameType(frame);
  if (CANCEL_TYPES.has(type)) return { kind: "cancelled" };
  if (ACTION_NEEDED_TYPES.has(type)) return { kind: "actionNeeded" };
  const mapper = Object.hasOwn(FRAME_MAPPERS, type) ? FRAME_MAPPERS[type] : undefined;
  return mapper ? mapper(frame) : IGNORE;
};

/** Request body of one turn (spec §6.1): a follow-up never repeats the agent or `isTemporary`. */
export const buildCompletionPayload = (
  content: string,
  messageId: string,
  conversationId: string | null,
): ICompletionPayload => {
  const message = { id: messageId, content };
  if (conversationId) {
    return { conversationId, isStream: true, suggestions: true, message };
  }
  return { agentId: LMT_AGENT_ID, isTemporary: true, isStream: true, suggestions: true, message };
};

const httpStatusOf = (error: unknown): number | undefined =>
  isRecord(error) && typeof error.status === "number" ? error.status : undefined;

export const isClientHttpError = (error: unknown): boolean => {
  const status = httpStatusOf(error);
  return status !== undefined && status >= 400 && status < 500;
};

/** A completion request the server refused before streaming because the credits ran out. */
export const isUsageLimitHttpError = (error: unknown): boolean =>
  isRecord(error) && isRecord(error.errors) && error.errors.category === USAGE_LIMIT;
