import { describe, expect, it } from "vitest";
import { HttpError } from "@seliseblocks/genesis-os/lib";
import {
  createLmtQueryAgentSchema,
  lmtQueryAgentFormDefaultValue,
  generateMessageId,
  getTimestampOrNow,
  isValidJSON,
  formatJSON,
  statusForAction,
  mapCompletionFrame,
  buildCompletionPayload,
  isClientHttpError,
  isUsageLimitHttpError,
} from "./utils";
import type { ICompletionFrame } from "@blocks-ai/types/agent.service.type";
import { parseCompletionBuffer } from "@blocks-ai/shared/utils/parse-completion-sse";
import {
  recordedCompletionStream,
  recordedConversationId,
  recordedSuggestions,
  recordedToolStatuses,
  rootUsageLimitFrame,
  usageLimitFrame,
} from "./__fixtures__/completion-stream";

describe("lmtQueryAgentSchema", () => {
  it("accepts a non-empty query within the length limit", () => {
    expect(createLmtQueryAgentSchema().safeParse({ query: "hello" }).success).toBe(true);
  });

  it("rejects an empty query", () => {
    const result = createLmtQueryAgentSchema().safeParse({ query: "" });
    expect(result.success).toBe(false);
  });

  it("rejects a query over 500 characters", () => {
    expect(createLmtQueryAgentSchema().safeParse({ query: "a".repeat(501) }).success).toBe(false);
  });

  it("exposes an empty default value", () => {
    expect(lmtQueryAgentFormDefaultValue).toEqual({ query: "" });
  });
});

describe("generateMessageId", () => {
  it("prefixes the id with the given type", () => {
    const id = generateMessageId("user");
    expect(id.startsWith("user-")).toBe(true);
  });

  it("produces unique ids", () => {
    expect(generateMessageId("a")).not.toBe(generateMessageId("a"));
  });
});

describe("getTimestampOrNow", () => {
  it("returns the string timestamp when given one", () => {
    expect(getTimestampOrNow("2024-01-01T00:00:00Z")).toBe("2024-01-01T00:00:00Z");
  });

  it("returns an ISO string when the input is not a string", () => {
    const result = getTimestampOrNow(12345);
    expect(typeof result).toBe("string");
    expect(() => new Date(result).toISOString()).not.toThrow();
  });
});

describe("isValidJSON", () => {
  it("returns true for an object literal string", () => {
    expect(isValidJSON('{"a":1}')).toBe(true);
  });

  it("returns false for a primitive JSON value", () => {
    expect(isValidJSON("42")).toBe(false);
  });

  it("returns false for invalid JSON", () => {
    expect(isValidJSON("{oops")).toBe(false);
  });
});

describe("formatJSON", () => {
  it("pretty-prints valid JSON", () => {
    expect(formatJSON('{"a":1}')).toBe('{\n  "a": 1\n}');
  });

  it("returns the original string when it is not JSON", () => {
    expect(formatJSON("not json")).toBe("not json");
  });
});

describe("statusForAction (H7, spec §6.4)", () => {
  it.each([
    ["Project_Gets", "LMT_QUERY_AGENT.STATUS_PROJECT"],
    ["GetBlocksServices", "LMT_QUERY_AGENT.STATUS_SERVICES"],
    ["GetTraces", "LMT_QUERY_AGENT.STATUS_TRACES"],
    ["GetTrace", "LMT_QUERY_AGENT.STATUS_TRACES"],
    ["GetLogs", "LMT_QUERY_AGENT.STATUS_LOGS"],
    ["GetLogsByDate", "LMT_QUERY_AGENT.STATUS_LOGS"],
    ["GetOperationalAnalytics", "LMT_QUERY_AGENT.STATUS_ANALYTICS"],
    ["GetServiceAnalytics", "LMT_QUERY_AGENT.STATUS_ANALYTICS"],
    ["execute", "LMT_QUERY_AGENT.STATUS_ANALYSING"],
    ["find_actions", "LMT_QUERY_AGENT.STATUS_THINKING"],
    ["describe_actions", "LMT_QUERY_AGENT.STATUS_THINKING"],
    ["SomethingNew", "LMT_QUERY_AGENT.STATUS_THINKING"],
    ["toString", "LMT_QUERY_AGENT.STATUS_THINKING"],
  ])("maps %s to %s", (action, key) => {
    expect(statusForAction(action)).toBe(key);
  });

  it("maps the Run Command step to analysing (T7) and a missing action to thinking", () => {
    expect(statusForAction("Run Action", "Run Command")).toBe("LMT_QUERY_AGENT.STATUS_ANALYSING");
    expect(statusForAction(undefined, "LMT & Tracing")).toBe("LMT_QUERY_AGENT.STATUS_THINKING");
    expect(statusForAction()).toBe("LMT_QUERY_AGENT.STATUS_THINKING");
  });
});

const streamed = (streamingResponse: ICompletionFrame["streamingResponse"]): ICompletionFrame => ({
  type: "ASSISTANT_STREAMED_RESPONSE",
  reason: "ACTIVE",
  streamingResponse,
});

describe("mapCompletionFrame (spec §6.2)", () => {
  it("stores the conversation id from CONVERSATION_CREATED, with tolerant lookups", () => {
    expect(
      mapCompletionFrame({ type: "CONVERSATION_CREATED", response: { conversationId: "c1" } }),
    ).toEqual({ kind: "conversation", conversationId: "c1" });
    expect(mapCompletionFrame({ type: "CONVERSATION_CREATED", response: { id: "c2" } })).toEqual({
      kind: "conversation",
      conversationId: "c2",
    });
    expect(mapCompletionFrame({ type: "CONVERSATION_CREATED", conversationId: "c3" })).toEqual({
      kind: "conversation",
      conversationId: "c3",
    });
    expect(mapCompletionFrame({ type: "CONVERSATION_CREATED", response: { id: 4 } })).toEqual({
      kind: "conversation",
      conversationId: undefined,
    });
  });

  it("maps USER_MESSAGE to the thinking status", () => {
    expect(mapCompletionFrame({ type: "USER_MESSAGE" })).toEqual({ kind: "thinking" });
  });

  it("maps a string LLM_ANSWER to text and ignores other data", () => {
    expect(mapCompletionFrame(streamed({ type: "LLM_ANSWER", data: "Hi" }))).toEqual({
      kind: "text",
      text: "Hi",
    });
    expect(mapCompletionFrame(streamed({ type: "LLM_ANSWER", data: { x: 1 } }))).toEqual({
      kind: "ignore",
    });
  });

  it("maps ANSWER_SEGMENT_COMPLETED to a segment end", () => {
    expect(mapCompletionFrame(streamed({ type: "ANSWER_SEGMENT_COMPLETED" }))).toEqual({
      kind: "segmentEnd",
    });
  });

  it("maps TOOL_CALL_STARTED by the action after the last colon, else the tool name", () => {
    expect(
      mapCompletionFrame(
        streamed({
          type: "TOOL_CALL_STARTED",
          data: { tool_name: "Run Action", args: { action_id: "tool:9:GetTraces" } },
        }),
      ),
    ).toEqual({ kind: "tool", statusKey: "LMT_QUERY_AGENT.STATUS_TRACES" });
    expect(
      mapCompletionFrame(streamed({ type: "TOOL_CALL_STARTED", data: { tool_name: "execute" } })),
    ).toEqual({ kind: "tool", statusKey: "LMT_QUERY_AGENT.STATUS_ANALYSING" });
    expect(
      mapCompletionFrame(
        streamed({
          type: "TOOL_CALL_STARTED",
          data: { tool_name: "Run", args: [], step: { params: { name: "Run Command" } } },
        }),
      ),
    ).toEqual({ kind: "tool", statusKey: "LMT_QUERY_AGENT.STATUS_ANALYSING" });
    expect(
      mapCompletionFrame(
        streamed({ type: "TOOL_CALL_STARTED", data: { tool_name: "x", step: { params: 1 } } }),
      ),
    ).toEqual({ kind: "tool", statusKey: "LMT_QUERY_AGENT.STATUS_THINKING" });
    expect(mapCompletionFrame(streamed({ type: "TOOL_CALL_STARTED" }))).toEqual({
      kind: "tool",
      statusKey: "LMT_QUERY_AGENT.STATUS_THINKING",
    });
  });

  it.each(["TOOL_CALL_COMPLETED", "TOKEN_ANALYTICS", "SEARCH_RESPONSE", "SOMETHING_NEW"])(
    "ignores %s",
    (type) => {
      expect(mapCompletionFrame(streamed({ type }))).toEqual({ kind: "ignore" });
    },
  );

  it("ignores ASSISTANT_STREAMED_RESPONSE without a streaming type and a frame without a type", () => {
    expect(mapCompletionFrame({ type: "ASSISTANT_STREAMED_RESPONSE" })).toEqual({ kind: "ignore" });
    expect(mapCompletionFrame({})).toEqual({ kind: "ignore" });
    expect(mapCompletionFrame({ type: "constructor" })).toEqual({ kind: "ignore" });
  });

  it("maps END_OF_STREAM without a reason to a normal end, ignoring the root reason (C21)", () => {
    expect(mapCompletionFrame(streamed({ type: "END_OF_STREAM" }))).toEqual({ kind: "end" });
    expect(mapCompletionFrame(streamed({ type: "END_OF_STREAM", reason: "" }))).toEqual({
      kind: "end",
    });
    expect(mapCompletionFrame(streamed({ type: "END_OF_STREAM", reason: 42 }))).toEqual({
      kind: "end",
    });
    expect(mapCompletionFrame({ type: "END_OF_STREAM", reason: "paused" })).toEqual({
      kind: "end",
    });
  });

  it.each(["approval_pending", "auth_pending", "paused", "x"])(
    "maps END_OF_STREAM with reason %s to action not available (D5, C9)",
    (reason) => {
      expect(mapCompletionFrame(streamed({ type: "END_OF_STREAM", reason }))).toEqual({
        kind: "actionNeeded",
      });
    },
  );

  it.each([
    "APPROVAL_REQUIRED",
    "approval_required",
    "AUTH_REQUIRED",
    "auth_required",
    "CONFIRM_REQUIRED",
    "confirm_required",
  ])("maps %s to action not available (D5, C9)", (type) => {
    expect(mapCompletionFrame(streamed({ type }))).toEqual({ kind: "actionNeeded" });
    expect(mapCompletionFrame({ type })).toEqual({ kind: "actionNeeded" });
  });

  it.each(["STREAM_CANCELLED", "QUEUED_REQUEST_CANCELLED", "STEER_CANCELLED"])(
    "maps %s to cancelled (C10)",
    (type) => {
      expect(mapCompletionFrame(streamed({ type }))).toEqual({ kind: "cancelled" });
    },
  );

  it("keeps the first three non-empty string suggestions, trimmed (H9)", () => {
    expect(
      mapCompletionFrame(
        streamed({ type: "SMART_SUGGESTIONS", data: [" A ", 1, "", "  ", "B", null, "C", "D"] }),
      ),
    ).toEqual({ kind: "suggestions", suggestions: ["A", "B", "C"] });
    expect(mapCompletionFrame(streamed({ type: "SMART_SUGGESTIONS", data: "A" }))).toEqual({
      kind: "suggestions",
      suggestions: [],
    });
  });

  it("maps the D4 usage-limit SERVER_ERROR, inside streamingResponse or at the root (D6)", () => {
    const [nested] = parseCompletionBuffer(usageLimitFrame()).frames;
    const [root] = parseCompletionBuffer(rootUsageLimitFrame()).frames;
    expect(mapCompletionFrame(nested)).toEqual({ kind: "error", usageLimit: true });
    expect(mapCompletionFrame(root)).toEqual({ kind: "error", usageLimit: true });
  });

  it("finds the usage limit in streamingResponse.data and response too (T5)", () => {
    expect(
      mapCompletionFrame(
        streamed({ type: "SERVER_ERROR", data: { category: "usage_limit", code: "x" } }),
      ),
    ).toEqual({ kind: "error", usageLimit: true });
    expect(
      mapCompletionFrame({
        type: "SERVER_ERROR",
        response: { category: "usage_limit" },
      }),
    ).toEqual({ kind: "error", usageLimit: true });
  });

  it("maps any other SERVER_ERROR to an agent error (C5)", () => {
    expect(mapCompletionFrame({ type: "SERVER_ERROR", error: "Backend exploded" })).toEqual({
      kind: "error",
      usageLimit: false,
    });
    expect(
      mapCompletionFrame(streamed({ type: "SERVER_ERROR", data: "usage_limit", category: "x" })),
    ).toEqual({ kind: "error", usageLimit: false });
  });

  it("maps the D4 recording in order (H16)", () => {
    const actions = parseCompletionBuffer(recordedCompletionStream).frames.map(mapCompletionFrame);
    expect(actions[0]).toEqual({ kind: "conversation", conversationId: recordedConversationId });
    expect(actions[1]).toEqual({ kind: "thinking" });
    const tools = actions.filter((a) => a.kind === "tool").map((a) => a.statusKey);
    expect(tools).toEqual(recordedToolStatuses);
    expect(actions.filter((a) => a.kind === "text")).toHaveLength(98);
    expect(actions.filter((a) => a.kind === "segmentEnd")).toHaveLength(2);
    expect(actions.at(-2)).toEqual({ kind: "end" });
    expect(actions.at(-1)).toEqual({ kind: "suggestions", suggestions: recordedSuggestions });
    expect(actions.some((a) => a.kind === "actionNeeded" || a.kind === "error")).toBe(false);
  });
});

describe("buildCompletionPayload (spec §6.1)", () => {
  it("names the agent and a temporary conversation on the first message (H1)", () => {
    expect(buildCompletionPayload("Hi", "m-1", null)).toEqual({
      agentId: "75b5dd26-f0c9-59e3-80cf-9fde4ba2dc76",
      isTemporary: true,
      isStream: true,
      suggestions: true,
      message: { id: "m-1", content: "Hi" },
    });
  });

  it("sends only the conversation id on a follow-up (H2)", () => {
    const payload = buildCompletionPayload("More", "m-2", "c1");
    expect(payload).toEqual({
      conversationId: "c1",
      isStream: true,
      suggestions: true,
      message: { id: "m-2", content: "More" },
    });
    expect(payload).not.toHaveProperty("agentId");
    expect(payload).not.toHaveProperty("isTemporary");
  });
});

describe("HTTP error helpers", () => {
  it("recognises 4xx errors only", () => {
    expect(isClientHttpError(new HttpError(404, { errors: {} }))).toBe(true);
    expect(isClientHttpError(new HttpError(400, { errors: {} }))).toBe(true);
    expect(isClientHttpError(new HttpError(500, { errors: {} }))).toBe(false);
    expect(isClientHttpError(new Error("network"))).toBe(false);
    expect(isClientHttpError(undefined)).toBe(false);
  });

  it("recognises a usage-limit refusal by its error category (H11)", () => {
    expect(isUsageLimitHttpError(new HttpError(402, { errors: { category: "usage_limit" } }))).toBe(
      true,
    );
    expect(isUsageLimitHttpError(new HttpError(402, { errors: { category: "other" } }))).toBe(
      false,
    );
    expect(isUsageLimitHttpError(new Error("x"))).toBe(false);
  });
});
