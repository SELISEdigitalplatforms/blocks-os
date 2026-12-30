export interface ICompletionMessage {
  id: string;
  content: string;
}

interface ICompletionPayloadBase {
  isStream: boolean;
  suggestions: boolean;
  message: ICompletionMessage;
}

/** First message of a conversation: names the agent and asks for a temporary conversation. */
export interface IFirstCompletionPayload extends ICompletionPayloadBase {
  agentId: string;
  isTemporary: boolean;
  conversationId?: never;
}

/** Follow-up: the server rejects `agentId` or `isTemporary` next to `conversationId`. */
export interface IFollowUpCompletionPayload extends ICompletionPayloadBase {
  conversationId: string;
  agentId?: never;
  isTemporary?: never;
}

export type ICompletionPayload = IFirstCompletionPayload | IFollowUpCompletionPayload;

export interface ICancelPayload {
  conversationId: string;
  userMessageId: string;
}

export interface ICancelResponse {
  type?: string;
  actorId?: string;
  cancelled: boolean;
}

export type StreamingResponseType =
  | "CONVERSATION_CREATED"
  | "USER_MESSAGE"
  | "LLM_ANSWER"
  | "ANSWER_SEGMENT_COMPLETED"
  | "TOOL_CALL_STARTED"
  | "TOOL_CALL_COMPLETED"
  | "TOKEN_ANALYTICS"
  | "END_OF_STREAM"
  | "SMART_SUGGESTIONS"
  | "STREAM_CANCELLED"
  | "QUEUED_REQUEST_CANCELLED"
  | "STEER_CANCELLED"
  | "SERVER_ERROR"
  | "APPROVAL_REQUIRED"
  | "AUTH_REQUIRED"
  | "CONFIRM_REQUIRED";

export interface ICompletionStreamingResponse {
  type?: string;
  data?: unknown;
  reason?: unknown;
  category?: string;
  code?: unknown;
  error?: unknown;
}

/** One `data:` frame of the completion stream. Loose on purpose: the agents API has no published contract. */
export interface ICompletionFrame {
  type?: string;
  response?: {
    conversationId?: unknown;
    id?: unknown;
    category?: unknown;
    [key: string]: unknown;
  };
  streamingResponse?: ICompletionStreamingResponse;
  conversationId?: unknown;
  category?: unknown;
  code?: unknown;
  error?: unknown;
  [key: string]: unknown;
}
