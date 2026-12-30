import { renderHook } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import { agentService } from "@blocks-ai/services/agent.service";
import { useLmtAgentCompletion } from "./use-agent";

vi.mock("@blocks-ai/services/agent.service", () => ({
  agentService: {
    completionSSE: vi.fn(),
    cancel: vi.fn(),
  },
}));

describe("useLmtAgentCompletion", () => {
  beforeEach(() => vi.clearAllMocks());
  afterEach(() => vi.clearAllMocks());

  it("exposes streamCompletion bound to agentService.completionSSE", async () => {
    const stream = {} as ReadableStream<Uint8Array>;
    vi.mocked(agentService.completionSSE).mockResolvedValue(stream);
    const { result } = renderHook(() => useLmtAgentCompletion(), { wrapper: createWrapper() });

    const payload = { conversationId: "c1" } as never;
    const signal = new AbortController().signal;
    const out = await result.current.streamCompletion(payload, signal);

    expect(agentService.completionSSE).toHaveBeenCalledWith(payload, signal);
    expect(out).toBe(stream);
  });

  it("exposes cancel bound to agentService.cancel", async () => {
    vi.mocked(agentService.cancel).mockResolvedValue({ cancelled: false });
    const { result } = renderHook(() => useLmtAgentCompletion(), { wrapper: createWrapper() });

    const body = { conversationId: "c1", userMessageId: "m-1" };
    await expect(result.current.cancel(body)).resolves.toEqual({ cancelled: false });
    expect(agentService.cancel).toHaveBeenCalledWith(body);
  });

  it("returns the same functions on every render", () => {
    const { result, rerender } = renderHook(() => useLmtAgentCompletion(), {
      wrapper: createWrapper(),
    });
    const first = result.current;
    rerender();
    expect(result.current.streamCompletion).toBe(first.streamCompletion);
    expect(result.current.cancel).toBe(first.cancel);
  });
});
