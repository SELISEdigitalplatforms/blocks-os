import { describe, expect, it } from "vitest";
import { frameType, parseCompletionBuffer } from "./parse-completion-sse";
import { recordedCompletionStream } from "@blocks-ai/components/lmt-query-agent/__fixtures__/completion-stream";

describe("parseCompletionBuffer", () => {
  it("reads one data frame", () => {
    const { frames, remaining } = parseCompletionBuffer('data: {"type":"USER_MESSAGE"}\n\n');
    expect(frames).toEqual([{ type: "USER_MESSAGE" }]);
    expect(remaining).toBe("");
  });

  it("reads several frames from one chunk, in order", () => {
    const { frames } = parseCompletionBuffer(
      'data: {"type":"A"}\n\ndata: {"type":"B"}\n\ndata:{"type":"C"}\n\n',
    );
    expect(frames.map((f) => f.type)).toEqual(["A", "B", "C"]);
  });

  it("joins a frame split across chunks (Ex 8)", () => {
    const first = parseCompletionBuffer('data: {"type":"US');
    expect(first.frames).toEqual([]);
    expect(first.remaining).toBe('data: {"type":"US');
    const second = parseCompletionBuffer(`${first.remaining}ER_MESSAGE"}\n\n: keepalive\n\n`);
    expect(second.frames).toEqual([{ type: "USER_MESSAGE" }]);
    expect(second.remaining).toBe("");
  });

  it("skips comment lines and comment-only blocks", () => {
    const { frames } = parseCompletionBuffer(
      ': connected\n\n: keepalive\n\n: keepalive\ndata: {"type":"X"}\n\n',
    );
    expect(frames).toEqual([{ type: "X" }]);
    expect(parseCompletionBuffer(": keepalive\n\n").frames).toEqual([]);
  });

  it("accepts \\r\\n separators", () => {
    const { frames, remaining } = parseCompletionBuffer(
      'data: {"type":"A"}\r\n\r\n: keepalive\r\n\r\ndata: {"type":"B"}\r\n\r\ndata: {"t',
    );
    expect(frames.map((f) => f.type)).toEqual(["A", "B"]);
    expect(remaining).toBe('data: {"t');
  });

  it("skips invalid JSON and non-object values without throwing", () => {
    const run = () =>
      parseCompletionBuffer(
        'data: {bad json}\n\ndata: 42\n\ndata: "text"\n\ndata: [1]\n\ndata: null\n\ndata:\n\ndata: {"type":"OK"}\n\n',
      );
    expect(run).not.toThrow();
    expect(run().frames).toEqual([{ type: "OK" }]);
  });

  it("joins multi-line data and ignores other fields", () => {
    const { frames } = parseCompletionBuffer('event: x\nid: 1\ndata: {"type":\ndata: "Y"}\n\n');
    expect(frames).toEqual([{ type: "Y" }]);
  });

  it("keeps only the incomplete tail as remaining (P4)", () => {
    const { remaining } = parseCompletionBuffer(`${'data: {"type":"A"}\n\n'.repeat(50)}data: {"ty`);
    expect(remaining).toBe('data: {"ty');
  });

  it("decodes a multi-byte character split across chunks with a streaming TextDecoder", () => {
    const bytes = new TextEncoder().encode('data: {"type":"LLM_ANSWER","text":"5 €"}\n\n');
    const euroStart = bytes.indexOf(0xe2);
    const decoder = new TextDecoder();
    let buffer = decoder.decode(bytes.slice(0, euroStart + 1), { stream: true });
    buffer += decoder.decode(bytes.slice(euroStart + 1), { stream: true });
    buffer += decoder.decode();
    expect(parseCompletionBuffer(buffer).frames).toEqual([{ type: "LLM_ANSWER", text: "5 €" }]);
  });

  it("reads the D4 recording into its 115 data frames", () => {
    const { frames, remaining } = parseCompletionBuffer(recordedCompletionStream);
    expect(frames).toHaveLength(115);
    expect(remaining).toBe("");
    expect(frameType(frames[0])).toBe("CONVERSATION_CREATED");
    expect(frameType(frames[114])).toBe("SMART_SUGGESTIONS");
  });
});

describe("frameType", () => {
  it("prefers streamingResponse.type over the root type", () => {
    expect(
      frameType({ type: "ASSISTANT_STREAMED_RESPONSE", streamingResponse: { type: "LLM_ANSWER" } }),
    ).toBe("LLM_ANSWER");
  });

  it("falls back to the root type and upper-cases it", () => {
    expect(frameType({ type: "conversation_created" })).toBe("CONVERSATION_CREATED");
    expect(frameType({ streamingResponse: { type: "auth_required" } })).toBe("AUTH_REQUIRED");
  });

  it("is empty when no type is present", () => {
    expect(frameType({})).toBe("");
    expect(frameType({ type: 5 as unknown as string })).toBe("");
  });
});
