import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import { getRuntimeEnv } from "@/lib/runtime-env";
import { agentService } from "./agent.service";
import type { ICompletionPayload } from "@blocks-ai/types/agent.service.type";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());
vi.mock("@/lib/runtime-env", () => ({
  getRuntimeEnv: vi.fn(() => "https://agents.test"),
}));

const payload: ICompletionPayload = {
  agentId: "75b5dd26-f0c9-59e3-80cf-9fde4ba2dc76",
  isTemporary: true,
  isStream: true,
  suggestions: true,
  message: { id: "m-1", content: "How many errors?" },
};

describe("agentService", () => {
  beforeEach(() => vi.clearAllMocks());
  afterEach(() => vi.clearAllMocks());

  it("completionSSE streams to the collaboration completion endpoint with SSE headers (H1)", async () => {
    const stream = {} as ReadableStream<Uint8Array>;
    vi.mocked(http.stream).mockResolvedValue(stream);
    const signal = new AbortController().signal;

    const result = await agentService.completionSSE(payload, signal);

    expect(getRuntimeEnv).toHaveBeenCalledWith("BLOCKS_AGENTS_BASE_URL");
    expect(http.stream).toHaveBeenCalledWith(
      "https://agents.test/api/collaboration/completion",
      payload,
      { Accept: "text/event-stream" },
      { absoluteUrl: true, signal },
    );
    expect(result).toBe(stream);
  });

  it("propagates errors from the stream layer", async () => {
    vi.mocked(http.stream).mockRejectedValue(new Error("stream failed"));
    await expect(agentService.completionSSE(payload, new AbortController().signal)).rejects.toThrow(
      "stream failed",
    );
  });

  it("cancel posts the conversation and user message ids to the cancel endpoint (H10)", async () => {
    vi.mocked(http.post).mockResolvedValue({ cancelled: true });
    const body = { conversationId: "c1", userMessageId: "m-1" };

    await expect(agentService.cancel(body)).resolves.toEqual({ cancelled: true });

    expect(http.post).toHaveBeenCalledWith(
      "https://agents.test/api/collaboration/cancel",
      body,
      undefined,
      { absoluteUrl: true },
    );
  });

  it("propagates cancel errors to the caller", async () => {
    vi.mocked(http.post).mockRejectedValue(new Error("404"));
    await expect(agentService.cancel({ conversationId: "c", userMessageId: "m" })).rejects.toThrow(
      "404",
    );
  });
});
