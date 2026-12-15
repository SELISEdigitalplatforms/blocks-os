import { Profiler } from "react";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { createMemoryRouter, MemoryRouter, Route, RouterProvider, Routes } from "react-router";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { HttpError } from "@seliseblocks/genesis-os/lib";
import type { ICompletionPayload } from "@blocks-ai/types/agent.service.type";
import {
  conversationCreated,
  endOfStream,
  llmAnswer,
  recordedAnswerEnd,
  recordedAnswerSnippet,
  recordedAnswerStart,
  recordedCompletionStream,
  recordedConversationId,
  recordedPreamble,
  recordedQuestion,
  recordedSuggestions,
  rootUsageLimitFrame,
  segmentCompleted,
  smartSuggestions,
  sseBlock,
  streamedFrame,
  tokenAnalytics,
  toolCallCompleted,
  toolCallStarted,
  usageLimitFrame,
  userMessage,
} from "./__fixtures__/completion-stream";

const h = vi.hoisted(() => ({
  streamCompletion: vi.fn(),
  cancel: vi.fn(),
}));

vi.mock("@blocks-ai/hooks/use-agent", () => ({
  useLmtAgentCompletion: () => ({ streamCompletion: h.streamCompletion, cancel: h.cancel }),
}));

import { LMTQueryAgent } from "./lmt-query-agent";

const LMT_AGENT_ID = "75b5dd26-f0c9-59e3-80cf-9fde4ba2dc76";
const UUID_V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const TEXT = {
  sending: "Sending...",
  thinking: "Thinking…",
  traces: "Fetching traces…",
  logs: "Fetching logs…",
  stopped: "Stopped",
  generic: "Something went wrong. Please try again later.",
  agentError: "The agent couldn't answer this time. Please try again.",
  actionNotAvailable: "The agent needs an action that isn't available here.",
  interrupted: "The answer was interrupted. Please try again.",
  noAnswer: "The agent didn't return an answer. Please try again.",
  credits: "Your project has no AI credits left. Add credits to keep using the Blocks Agent.",
  openCredits: "Open AI credits",
};

/** A stream the test feeds by hand. Aborting the request errors it, as fetch does. */
const createControlledStream = (signal?: AbortSignal) => {
  const encoder = new TextEncoder();
  let controller!: ReadableStreamDefaultController<Uint8Array>;
  let finished = false;
  const stream = new ReadableStream<Uint8Array>({
    start(c) {
      controller = c;
    },
  });
  const fail = (error: unknown) => {
    if (finished) return;
    finished = true;
    controller.error(error);
  };
  signal?.addEventListener("abort", () => fail(new DOMException("Aborted", "AbortError")));
  return {
    stream,
    push: (text: string) => {
      if (!finished) controller.enqueue(encoder.encode(text));
    },
    pushBytes: (bytes: Uint8Array) => {
      if (!finished) controller.enqueue(bytes);
    },
    close: () => {
      if (finished) return;
      finished = true;
      controller.close();
    },
    fail,
  };
};

type Controlled = ReturnType<typeof createControlledStream>;

interface Call {
  payload: ICompletionPayload;
  signal: AbortSignal;
  stream: Controlled;
}

let calls: Call[] = [];

/** Every completion request gets a fresh controlled stream; tests drive it via `calls`. */
const serveControlledStreams = () => {
  h.streamCompletion.mockImplementation(
    async (payload: ICompletionPayload, signal: AbortSignal) => {
      const stream = createControlledStream(signal);
      calls.push({ payload, signal, stream });
      return stream.stream;
    },
  );
};

const lastCall = () => calls[calls.length - 1];

const panel = (props: Partial<Parameters<typeof LMTQueryAgent>[0]> = {}) => (
  <LMTQueryAgent agentName="LMT Assistant" {...props} />
);

const renderPanel = (props: Partial<Parameters<typeof LMTQueryAgent>[0]> = {}) =>
  render(
    <MemoryRouter initialEntries={["/app/p-1/lmt/tracing"]}>
      <Routes>
        <Route path="/app/:itemId/lmt/tracing" element={panel(props)} />
      </Routes>
    </MemoryRouter>,
  );

const textarea = () => screen.getByLabelText("Message input") as HTMLTextAreaElement;
const statusLine = () => screen.queryByRole("status");
/** The status text (the live region also holds the dots and their keyframes). */
const statusText = () => statusLine()?.querySelector(".truncate")?.textContent ?? null;

/** Sends a message and waits until its request is made. */
const sendAndWait = async (user: ReturnType<typeof userEvent.setup>, text: string) => {
  const before = calls.length;
  await user.type(textarea(), text);
  await user.keyboard("{Enter}");
  await waitFor(() => expect(calls).toHaveLength(before + 1));
  return lastCall();
};

const push = async (call: Call, text: string) => {
  await act(async () => {
    call.stream.push(text);
  });
};

const close = async (call: Call) => {
  await act(async () => {
    call.stream.close();
  });
};

const expectTurnEnded = async () => {
  await waitFor(() => expect(textarea().disabled).toBe(false));
  expect(screen.getByRole("button", { name: "Send message" })).toBeTruthy();
  expect(screen.queryByRole("button", { name: "Stop" })).toBeNull();
  expect(statusLine()).toBeNull();
  await waitFor(() => expect(document.activeElement).toBe(textarea()));
};

/** Splits the recording into its SSE blocks (each with its blank line). */
const recordedBlocks = () =>
  recordedCompletionStream
    .split("\n\n")
    .filter((block) => block !== "")
    .map((block) => `${block}\n\n`);

describe("LMTQueryAgent", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    calls = [];
    serveControlledStreams();
    h.cancel.mockResolvedValue({ cancelled: true });
    // Frames are applied on the next animation frame (P1); run it right after the current task.
    vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) =>
      window.setTimeout(() => callback(0), 0),
    );
    vi.stubGlobal("cancelAnimationFrame", (id: number) => window.clearTimeout(id));
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("renders the agent name and the empty conversation from keys (H14, T8)", () => {
    renderPanel({ questions: ["What is X?"] });
    expect(screen.getByText("LMT Assistant")).toBeTruthy();
    expect(screen.getByText("Hello! How can I assist you today?")).toBeTruthy();
    expect(screen.getByText("What is X?")).toBeTruthy();
  });

  it("invokes onClose when the close button is pressed", async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    renderPanel({ onClose });
    const closeButton = screen
      .getAllByRole("button")
      .find((b) => b.className.includes("rounded-full")) as HTMLButtonElement;
    await user.click(closeButton);
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it("sends the first message to the completion endpoint with the agent and a UUID (H1)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "  How many errors?  ");

    expect(h.streamCompletion).toHaveBeenCalledTimes(1);
    expect(call.payload).toEqual({
      agentId: LMT_AGENT_ID,
      isTemporary: true,
      isStream: true,
      suggestions: true,
      message: { id: expect.stringMatching(UUID_V4), content: "How many errors?" },
    });
    expect(call.payload).not.toHaveProperty("conversationId");
    expect(call.signal.aborted).toBe(false);
    expect(screen.getByText("How many errors?")).toBeTruthy();
    expect(statusText()).toBe(TEXT.sending);
    expect(textarea().disabled).toBe(true);
    expect(screen.getByRole("button", { name: "Stop" })).toBeTruthy();
  });

  it("plays the D4 recording in one chunk: answer, chips and the follow-up conversation (H16, H9, H2)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, recordedQuestion);
    await push(call, recordedCompletionStream);

    expect(await screen.findByText(recordedAnswerSnippet)).toBeTruthy();
    expect(screen.getByText(recordedAnswerStart)).toBeTruthy();
    expect(screen.getByText(recordedAnswerEnd)).toBeTruthy();
    expect(screen.queryByText(recordedPreamble)).toBeNull();
    for (const suggestion of recordedSuggestions) {
      expect(screen.getByRole("button", { name: suggestion })).toBeTruthy();
    }
    expect(screen.queryByText(TEXT.noAnswer)).toBeNull();
    await expectTurnEnded();

    await user.click(screen.getByRole("button", { name: recordedSuggestions[0] }));
    await waitFor(() => expect(calls).toHaveLength(2));
    expect(calls[1].payload).toEqual({
      conversationId: recordedConversationId,
      isStream: true,
      suggestions: true,
      message: { id: expect.stringMatching(UUID_V4), content: recordedSuggestions[0] },
    });
    expect(calls[1].payload.message.id).not.toBe(calls[0].payload.message.id);
    expect(calls[0].signal.aborted).toBe(true);
    expect(h.cancel).not.toHaveBeenCalled();
    // Suggestions belong to one answer: a new message clears them.
    expect(screen.queryByRole("button", { name: recordedSuggestions[1] })).toBeNull();
  });

  it("plays the D4 recording frame by frame: preamble as status, tool statuses, live answer (H4, H7, H16)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, recordedQuestion);
    const blocks = recordedBlocks();
    const statusAfterTool = [recordedPreamble, TEXT.thinking, TEXT.traces, TEXT.logs, TEXT.logs];
    let tools = 0;
    let sawPreambleBubble = false;
    for (const block of blocks) {
      await push(call, block);
      if (block.includes('"type":"ANSWER_SEGMENT_COMPLETED"') && tools === 0) {
        await waitFor(() => expect(screen.getByText(recordedPreamble)).toBeTruthy());
        sawPreambleBubble = true;
      }
      if (block.includes('"type":"TOOL_CALL_STARTED"')) {
        const expected = statusAfterTool[tools];
        tools += 1;
        await waitFor(() => expect(statusText()).toBe(expected));
        if (tools === 1) {
          // The preamble left the conversation and is only the status line now (D1).
          expect(within(statusLine() as HTMLElement).getByText(recordedPreamble)).toBeTruthy();
          expect(screen.getAllByText(recordedPreamble)).toHaveLength(1);
        }
      }
      if (block.includes('"type":"LLM_ANSWER"') && tools === 5) {
        await waitFor(() => expect(statusText()).toBeNull());
        expect(document.querySelector("span.animate-pulse")).not.toBeNull();
      }
    }
    expect(sawPreambleBubble).toBe(true);
    expect(tools).toBe(5);
    await close(call);
    expect(await screen.findByText(recordedAnswerSnippet)).toBeTruthy();
    expect(screen.queryByText(recordedPreamble)).toBeNull();
    expect(document.querySelector("span.animate-pulse")).toBeNull();
    expect(screen.getAllByRole("button", { name: /spans|services/ })).toHaveLength(3);
    await expectTurnEnded();
  });

  it("plays the D4 recording in 7-byte chunks, splitting multi-byte characters (C14)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, recordedQuestion);
    const bytes = new TextEncoder().encode(recordedCompletionStream);
    await act(async () => {
      for (let i = 0; i < bytes.length; i += 7) call.stream.pushBytes(bytes.slice(i, i + 7));
      call.stream.close();
    });
    expect(await screen.findByText(recordedAnswerSnippet)).toBeTruthy();
    expect(screen.getByText(/Latency was flat and healthy: ~31–36 ms/)).toBeTruthy();
    expect(screen.getByText(/no error or failed status codes/)).toBeTruthy();
    expect(screen.queryByText(recordedPreamble)).toBeNull();
    for (const suggestion of recordedSuggestions) {
      expect(screen.getByRole("button", { name: suggestion })).toBeTruthy();
    }
    await expectTurnEnded();
  });

  it("applies all chunks that arrive between two animation frames in one update (H3, P1)", async () => {
    const frames: FrameRequestCallback[] = [];
    const raf = vi.fn((callback: FrameRequestCallback) => frames.push(callback));
    vi.stubGlobal("requestAnimationFrame", raf);
    let commits = 0;
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={["/app/p-1/lmt/tracing"]}>
        <Routes>
          <Route
            path="/app/:itemId/lmt/tracing"
            element={
              <Profiler id="panel" onRender={() => (commits += 1)}>
                {panel()}
              </Profiler>
            }
          />
        </Routes>
      </MemoryRouter>,
    );
    const call = await sendAndWait(user, "Count");
    const chunks = Array.from({ length: 150 }, (_, i) => `w${i} `);
    await push(call, chunks.map(llmAnswer).join(""));
    await waitFor(() => expect(raf).toHaveBeenCalledTimes(1));
    expect(screen.queryByText(/w0 w1/)).toBeNull();
    const before = commits;

    await act(async () => {
      frames.splice(0).forEach((callback) => callback(0));
    });

    expect(commits).toBe(before + 1);
    const message = screen.getByText(/w0 w1 w2/);
    expect(message.textContent?.trim()).toBe(chunks.join("").trim());
    expect(raf).toHaveBeenCalledTimes(1);
  });

  it("causes no render for comment-only (keepalive) frames (P3)", async () => {
    let commits = 0;
    const user = userEvent.setup();
    render(
      <MemoryRouter initialEntries={["/app/p-1/lmt/tracing"]}>
        <Routes>
          <Route
            path="/app/:itemId/lmt/tracing"
            element={
              <Profiler id="panel" onRender={() => (commits += 1)}>
                {panel()}
              </Profiler>
            }
          />
        </Routes>
      </MemoryRouter>,
    );
    const call = await sendAndWait(user, "Slow question");
    await push(call, ": connected\n\n");
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 10));
    });
    const before = commits;
    for (let i = 0; i < 5; i += 1) await push(call, ": keepalive\n\n");
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 10));
    });
    expect(commits).toBe(before);
    expect(statusText()).toBe(TEXT.sending);
  });

  it("keeps a single segment followed by END_OF_STREAM as the answer (H5, Ex 2)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Health?");
    await push(
      call,
      conversationCreated() +
        llmAnswer("Everything looks healthy.") +
        segmentCompleted() +
        tokenAnalytics() +
        endOfStream(),
    );
    expect(await screen.findByText("Everything looks healthy.")).toBeTruthy();
    await expectTurnEnded();
    expect(screen.queryByText(TEXT.noAnswer)).toBeNull();
  });

  it("joins a held first segment with the next text after non-deciding frames (H5)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(
      call,
      conversationCreated() +
        llmAnswer("First part.") +
        segmentCompleted() +
        tokenAnalytics() +
        toolCallCompleted() +
        sseBlock({ type: "SOMETHING_NEW" }) +
        llmAnswer("Second part.") +
        endOfStream(),
    );
    const first = await screen.findByText("First part.");
    const second = screen.getByText("Second part.");
    expect(first).not.toBe(second);
    expect(first.tagName).toBe("P");
    expect(second.tagName).toBe("P");
    expect(statusLine()).toBeNull();
  });

  it("never moves a later segment: it stays in the answer and the tool sets its status (H6, H7)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(
      call,
      conversationCreated() +
        llmAnswer("Intro.") +
        segmentCompleted() +
        llmAnswer("Middle.") +
        segmentCompleted() +
        toolCallStarted("GetLogs"),
    );
    await waitFor(() => expect(statusText()).toBe(TEXT.logs));
    expect(screen.getByText("Intro.")).toBeTruthy();
    expect(screen.getByText("Middle.")).toBeTruthy();

    await push(call, llmAnswer("End."));
    await waitFor(() => expect(statusText()).toBeNull());
    await push(call, endOfStream());
    expect(await screen.findByText("End.")).toBeTruthy();
    expect(screen.getByText("Middle.")).toBeTruthy();
    await expectTurnEnded();
  });

  it("moves a preamble to the status line; the next tool call sets a mapped status (D1, H4)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated());
    await waitFor(() => expect(statusText()).toBe(TEXT.thinking));
    await push(call, llmAnswer("Let me check **your** traces."));
    await waitFor(() => expect(statusText()).toBeNull());
    await push(call, segmentCompleted() + tokenAnalytics() + toolCallStarted("GetTraces"));
    // Plain text, not Markdown (C16).
    await waitFor(() => expect(statusText()).toBe("Let me check **your** traces."));
    expect(screen.queryByText("your")).toBeNull();
    await push(call, toolCallStarted("GetTraces"));
    await waitFor(() => expect(statusText()).toBe(TEXT.traces));
    await push(call, llmAnswer("3 services had errors") + llmAnswer(" in the last hour."));
    await push(
      call,
      endOfStream() +
        smartSuggestions([
          "Show the slowest traces",
          "Which service failed most?",
          "Show logs",
          "Extra",
        ]),
    );
    expect(await screen.findByText("3 services had errors in the last hour.")).toBeTruthy();
    expect(screen.queryByText(/Let me check/)).toBeNull();
    expect(await screen.findByRole("button", { name: "Show logs" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Extra" })).toBeNull();
  });

  it("shows no-answer when only a moved preamble came before END_OF_STREAM", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, llmAnswer("Checking.") + segmentCompleted() + toolCallStarted("GetLogs"));
    await waitFor(() => expect(statusText()).toBe("Checking."));
    await push(call, endOfStream());
    expect(await screen.findByText(TEXT.noAnswer)).toBeTruthy();
    await expectTurnEnded();
  });

  it("treats empty text chunks as no text (C8)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated() + llmAnswer("") + llmAnswer("") + endOfStream());
    expect(await screen.findByText(TEXT.noAnswer)).toBeTruthy();
  });

  it("shows the thinking status for a whitespace-only preamble (D1)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, llmAnswer("  ") + segmentCompleted() + toolCallStarted("GetLogs"));
    await waitFor(() => expect(statusText()).toBe(TEXT.thinking));
  });

  it("keeps one status live region for the whole turn (§4.3, T2)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    const region = screen.getByRole("status");
    await push(call, conversationCreated());
    await waitFor(() => expect(statusText()).toBe(TEXT.thinking));
    await push(call, toolCallStarted("GetTraces"));
    await waitFor(() => expect(statusText()).toBe(TEXT.traces));
    await push(call, llmAnswer("Text"));
    await waitFor(() => expect(statusText()).toBeNull());
    expect(screen.getByRole("status")).toBe(region);
    await push(call, toolCallStarted("GetLogs"));
    await waitFor(() => expect(statusText()).toBe(TEXT.logs));
    expect(screen.getByRole("status")).toBe(region);
  });

  it("shows no-answer for END_OF_STREAM without any text (C8)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated() + userMessage() + endOfStream());
    expect(await screen.findByText(TEXT.noAnswer)).toBeTruthy();
    await expectTurnEnded();
  });

  it("keeps partial text and shows interrupted when the stream closes without an end (C8)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated() + llmAnswer("Half"));
    await close(call);
    expect(await screen.findByText(TEXT.interrupted)).toBeTruthy();
    expect(screen.getByText("Half")).toBeTruthy();
    expect(document.querySelector("span.animate-pulse")).toBeNull();
    await expectTurnEnded();
  });

  it("reads a last frame that has no blank line before the stream closes", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(
      call,
      llmAnswer("Done") +
        `data: ${JSON.stringify({ streamingResponse: { type: "END_OF_STREAM" } })}`,
    );
    await close(call);
    expect(await screen.findByText("Done")).toBeTruthy();
    expect(screen.queryByText(TEXT.interrupted)).toBeNull();
  });

  it("shows chips only after END_OF_STREAM, first three, and a click sends a follow-up (H9)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated("c9") + llmAnswer("Answer") + endOfStream());
    await expectTurnEnded();
    await push(call, smartSuggestions(["One", "Two", "Three", "Four"]));
    expect(await screen.findByRole("button", { name: "One" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Three" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Four" })).toBeNull();

    await user.click(screen.getByRole("button", { name: "Two" }));
    await waitFor(() => expect(calls).toHaveLength(2));
    expect(calls[1].payload).toMatchObject({ conversationId: "c9", message: { content: "Two" } });
    expect(calls[1].payload).not.toHaveProperty("agentId");
    expect(calls[1].payload).not.toHaveProperty("isTemporary");
  });

  it("sends a host question from the empty state as the first message", async () => {
    const user = userEvent.setup();
    renderPanel({ questions: ["  Any errors today?  "] });
    await user.click(screen.getByRole("button", { name: /Any errors today\?/ }));
    await waitFor(() => expect(calls).toHaveLength(1));
    expect(calls[0].payload).toMatchObject({
      agentId: LMT_AGENT_ID,
      message: { content: "Any errors today?" },
    });
  });

  it("Stop cancels with the turn's ids, keeps the partial text and the conversation (H10, Ex 4)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Slow one");
    await push(call, conversationCreated("c1") + llmAnswer("Partial"));
    await screen.findByText("Partial");

    await user.click(screen.getByRole("button", { name: "Stop" }));

    expect(h.cancel).toHaveBeenCalledTimes(1);
    expect(h.cancel).toHaveBeenCalledWith({
      conversationId: "c1",
      userMessageId: call.payload.message.id,
    });
    expect(call.signal.aborted).toBe(true);
    expect(screen.getByText("Partial")).toBeTruthy();
    expect(screen.getByText(TEXT.stopped)).toBeTruthy();
    expect(screen.queryByText(TEXT.generic)).toBeNull();
    await expectTurnEnded();

    const next = await sendAndWait(user, "Again");
    expect(next.payload).toMatchObject({ conversationId: "c1" });
    expect(h.cancel).toHaveBeenCalledTimes(1);
  });

  it("Stop before CONVERSATION_CREATED only aborts, says Stopped and starts anew next time (C2)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "First");
    await user.click(screen.getByRole("button", { name: "Stop" }));

    expect(h.cancel).not.toHaveBeenCalled();
    expect(call.signal.aborted).toBe(true);
    expect(await screen.findByText(TEXT.stopped)).toBeTruthy();
    await expectTurnEnded();

    const next = await sendAndWait(user, "Second");
    expect(next.payload).toMatchObject({ agentId: LMT_AGENT_ID, isTemporary: true });
  });

  it("shows nothing when Stop aborts a pending fetch (HttpError 500) (C1)", async () => {
    h.streamCompletion.mockImplementationOnce(
      (_payload: ICompletionPayload, signal: AbortSignal) =>
        new Promise((_resolve, reject) => {
          signal.addEventListener("abort", () =>
            reject(new HttpError(500, { errors: { general: "aborted" } })),
          );
        }),
    );
    const user = userEvent.setup();
    renderPanel();
    await user.type(textarea(), "Q");
    await user.keyboard("{Enter}");
    await waitFor(() => expect(h.streamCompletion).toHaveBeenCalledTimes(1));
    await user.click(screen.getByRole("button", { name: "Stop" }));
    await expectTurnEnded();
    expect(screen.getByText(TEXT.stopped)).toBeTruthy();
    expect(screen.queryByText(TEXT.generic)).toBeNull();
  });

  it("shows nothing when Stop aborts during reader.read() (raw AbortError) (C1)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated() + llmAnswer("Some"));
    await screen.findByText("Some");
    await user.click(screen.getByRole("button", { name: "Stop" }));
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 10));
    });
    expect(screen.queryByText(TEXT.generic)).toBeNull();
    expect(screen.queryByText(TEXT.interrupted)).toBeNull();
    expect(screen.getAllByText(TEXT.stopped)).toHaveLength(1);
  });

  it("ignores a failing cancel request (C3)", async () => {
    h.cancel.mockRejectedValue(new HttpError(404, { errors: { general: "not found" } }));
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated() + llmAnswer("Partial"));
    await screen.findByText("Partial");
    await user.click(screen.getByRole("button", { name: "Stop" }));
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 10));
    });
    expect(h.cancel).toHaveBeenCalledTimes(1);
    expect(screen.queryByText(TEXT.generic)).toBeNull();
    expect(screen.getByText(TEXT.stopped)).toBeTruthy();
  });

  it("cancels once and aborts when the panel unmounts during a turn (C4)", async () => {
    const user = userEvent.setup();
    const { unmount } = renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated("c4") + llmAnswer("Partial"));
    await screen.findByText("Partial");

    unmount();
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 10));
    });

    expect(call.signal.aborted).toBe(true);
    expect(h.cancel).toHaveBeenCalledTimes(1);
    expect(h.cancel).toHaveBeenCalledWith({
      conversationId: "c4",
      userMessageId: call.payload.message.id,
    });
  });

  it("only aborts on unmount after END_OF_STREAM (C4)", async () => {
    const user = userEvent.setup();
    const { unmount } = renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated("c4") + llmAnswer("Done") + endOfStream());
    await expectTurnEnded();
    unmount();
    expect(call.signal.aborted).toBe(true);
    expect(h.cancel).not.toHaveBeenCalled();
  });

  it("shows the agent error, never the server's text, for a SERVER_ERROR frame (C5)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(
      call,
      conversationCreated() +
        llmAnswer("Partial answer") +
        sseBlock({ type: "SERVER_ERROR", error: "Backend exploded" }) +
        smartSuggestions(["Late chip"]),
    );
    expect(await screen.findByText(TEXT.agentError)).toBeTruthy();
    expect(screen.getByText("Partial answer")).toBeTruthy();
    expect(screen.queryByText(/Backend exploded/)).toBeNull();
    expect(screen.queryByRole("button", { name: "Late chip" })).toBeNull();
    await expectTurnEnded();
  });

  it.each([
    ["401 after the refresh", new HttpError(401, { errors: { general: "Session expired" } })],
    ["409 session moved", new HttpError(409, { errors: { general: "moved" } })],
    ["400", new HttpError(400, { errors: { general: "bad" } })],
    ["500", new HttpError(500, { errors: { general: "x" } })],
    ["a network error", new TypeError("Failed to fetch")],
  ])("shows the generic error when the request fails with %s (C6)", async (_label, error) => {
    h.streamCompletion.mockRejectedValueOnce(error);
    const user = userEvent.setup();
    renderPanel();
    await user.type(textarea(), "Q");
    await user.keyboard("{Enter}");
    expect(await screen.findByText(TEXT.generic)).toBeTruthy();
    expect(screen.queryByText(/Session expired|moved|bad/)).toBeNull();
    await expectTurnEnded();
  });

  it("keeps partial text and shows the generic error when the stream breaks (C6)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated() + llmAnswer("Half"));
    await screen.findByText("Half");
    await act(async () => {
      call.stream.fail(new TypeError("network error"));
    });
    expect(await screen.findByText(TEXT.generic)).toBeTruthy();
    expect(screen.getByText("Half")).toBeTruthy();
    await expectTurnEnded();
  });

  it("clears the conversation after a 4xx follow-up so the next message starts anew (C7, Ex 7)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q1");
    await push(call, conversationCreated("c1") + llmAnswer("A1") + endOfStream());
    await expectTurnEnded();

    h.streamCompletion.mockRejectedValueOnce(new HttpError(404, { errors: { general: "gone" } }));
    await user.type(textarea(), "Q2");
    await user.keyboard("{Enter}");
    expect(await screen.findByText(TEXT.generic)).toBeTruthy();
    expect(h.streamCompletion.mock.calls[1][0]).toMatchObject({ conversationId: "c1" });
    await expectTurnEnded();

    const next = await sendAndWait(user, "Q3");
    expect(next.payload).toMatchObject({ agentId: LMT_AGENT_ID, isTemporary: true });
    expect(next.payload).not.toHaveProperty("conversationId");
  });

  it("keeps the conversation after a 5xx follow-up", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q1");
    await push(call, conversationCreated("c1") + llmAnswer("A1") + endOfStream());
    await expectTurnEnded();
    h.streamCompletion.mockRejectedValueOnce(new HttpError(503, { errors: {} }));
    await user.type(textarea(), "Q2");
    await user.keyboard("{Enter}");
    expect(await screen.findByText(TEXT.generic)).toBeTruthy();
    await expectTurnEnded();
    const next = await sendAndWait(user, "Q3");
    expect(next.payload).toMatchObject({ conversationId: "c1" });
  });

  it.each([
    ["APPROVAL_REQUIRED", streamedFrame("APPROVAL_REQUIRED", { data: {} })],
    ["auth_required", streamedFrame("auth_required", { data: {} })],
    ["confirm_required", sseBlock({ type: "confirm_required" })],
    ["END_OF_STREAM approval_pending", endOfStream({ reason: "approval_pending" })],
    ["END_OF_STREAM auth_pending", endOfStream({ reason: "auth_pending" })],
    ["END_OF_STREAM paused", endOfStream({ reason: "paused" })],
    ["END_OF_STREAM x", endOfStream({ reason: "x" })],
  ])(
    "keeps the text and says the action is not available once for %s (C9, D5)",
    async (_label, frame) => {
      const user = userEvent.setup();
      renderPanel();
      const call = await sendAndWait(user, "Q");
      await push(
        call,
        conversationCreated() +
          llmAnswer("Looking") +
          frame +
          endOfStream() +
          streamedFrame("APPROVAL_REQUIRED") +
          smartSuggestions(["E2E late chip"]),
      );
      expect(await screen.findByText(TEXT.actionNotAvailable)).toBeTruthy();
      expect(screen.getAllByText(TEXT.actionNotAvailable)).toHaveLength(1);
      expect(screen.getByText("Looking")).toBeTruthy();
      expect(screen.queryByText(TEXT.noAnswer)).toBeNull();
      expect(screen.queryByRole("button", { name: "E2E late chip" })).toBeNull();
      await expectTurnEnded();
    },
  );

  it.each([
    ["an empty reason", ""],
    ["a non-string reason", 42],
  ])("treats END_OF_STREAM with %s as a normal end (C21)", async (_label, reason) => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(
      call,
      conversationCreated() +
        llmAnswer("Fine") +
        endOfStream({ reason }) +
        smartSuggestions(["Chip"]),
    );
    expect(await screen.findByRole("button", { name: "Chip" })).toBeTruthy();
    expect(screen.queryByText(TEXT.actionNotAvailable)).toBeNull();
  });

  it.each(["STREAM_CANCELLED", "QUEUED_REQUEST_CANCELLED", "STEER_CANCELLED"])(
    "handles %s as stopped without calling cancel (C10)",
    async (type) => {
      const user = userEvent.setup();
      renderPanel();
      const call = await sendAndWait(user, "Q");
      await push(call, conversationCreated() + llmAnswer("Partial") + streamedFrame(type));
      expect(await screen.findByText(TEXT.stopped)).toBeTruthy();
      expect(screen.getByText("Partial")).toBeTruthy();
      expect(h.cancel).not.toHaveBeenCalled();
      await expectTurnEnded();
    },
  );

  it("says Stopped as its own message for a cancel frame before any text (C10)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated() + streamedFrame("STREAM_CANCELLED"));
    expect(await screen.findByText(TEXT.stopped)).toBeTruthy();
    await expectTurnEnded();
  });

  it("keeps a held first segment as the partial answer on Stop (C11)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, conversationCreated("c1") + llmAnswer("Held text.") + segmentCompleted());
    await screen.findByText("Held text.");
    await user.click(screen.getByRole("button", { name: "Stop" }));
    expect(screen.getByText("Held text.")).toBeTruthy();
    expect(screen.getByText(TEXT.stopped)).toBeTruthy();
    expect(statusLine()).toBeNull();
  });

  it("keeps a held first segment as the partial answer on an error frame (C11)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(
      call,
      conversationCreated() +
        llmAnswer("Held text.") +
        segmentCompleted() +
        tokenAnalytics() +
        sseBlock({ type: "SERVER_ERROR", error: "boom" }),
    );
    expect(await screen.findByText(TEXT.agentError)).toBeTruthy();
    expect(screen.getByText("Held text.")).toBeTruthy();
  });

  it("ignores Enter and repeated sends while a turn is active (C12)", async () => {
    renderPanel({ questions: ["Q from host"] });
    const question = screen.getByRole("button", { name: "Q from host" });
    fireEvent.click(question);
    fireEvent.click(question);
    await waitFor(() => expect(calls).toHaveLength(1));

    fireEvent.change(textarea(), { target: { value: "Another" } });
    fireEvent.keyDown(textarea(), { key: "Enter" });
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 10));
    });
    expect(h.streamCompletion).toHaveBeenCalledTimes(1);
  });

  it("aborts the open stream of a finished turn on a new send and drops its late chips (C13)", async () => {
    // The first stream ignores both the abort and reader.cancel(), so a late frame still reaches
    // the panel's read loop, which must drop it.
    const encoder = new TextEncoder();
    const queue: Uint8Array[] = [];
    let wake: (() => void) | null = null;
    const stubborn = {
      push: (text: string) => {
        queue.push(encoder.encode(text));
        wake?.();
      },
      pushBytes: () => {},
      close: () => {},
      fail: () => {},
      stream: {
        getReader: () => ({
          read: async () => {
            while (queue.length === 0) await new Promise<void>((resolve) => (wake = resolve));
            return { done: false, value: queue.shift() };
          },
          cancel: async () => {},
        }),
      } as unknown as ReadableStream<Uint8Array>,
    };
    h.streamCompletion.mockImplementationOnce(
      async (payload: ICompletionPayload, signal: AbortSignal) => {
        calls.push({ payload, signal, stream: stubborn });
        return stubborn.stream;
      },
    );
    const user = userEvent.setup();
    renderPanel();
    const first = await sendAndWait(user, "Q1");
    await push(first, conversationCreated("c1") + llmAnswer("A1") + endOfStream());
    await expectTurnEnded();

    const second = await sendAndWait(user, "Q2");
    expect(first.signal.aborted).toBe(true);
    expect(h.cancel).not.toHaveBeenCalled();
    await push(second, llmAnswer("A2") + endOfStream());
    await screen.findByText("A2");
    await expectTurnEnded();
    // The answer of the new turn is the last message now, where chips would show.
    await push(first, smartSuggestions(["Old chip"]));
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 10));
    });
    expect(screen.queryByRole("button", { name: "Old chip" })).toBeNull();
    await push(second, smartSuggestions(["New chip"]));
    expect(await screen.findByRole("button", { name: "New chip" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Old chip" })).toBeNull();
  });

  it("ends the turn silently and forgets the conversation when the project changes (C15, T4)", async () => {
    const router = createMemoryRouter([{ path: "/app/:itemId/lmt/tracing", element: panel() }], {
      initialEntries: ["/app/p-1/lmt/tracing"],
    });
    const user = userEvent.setup();
    render(<RouterProvider router={router} />);
    const first = await sendAndWait(user, "Q1");
    await push(first, conversationCreated("c1") + llmAnswer("A1"));
    await screen.findByText("A1");

    await act(async () => {
      await router.navigate("/app/p-2/lmt/tracing");
    });

    expect(first.signal.aborted).toBe(true);
    expect(h.cancel).toHaveBeenCalledWith({
      conversationId: "c1",
      userMessageId: first.payload.message.id,
    });
    expect(screen.queryByText(TEXT.stopped)).toBeNull();
    await expectTurnEnded();

    const next = await sendAndWait(user, "Q2");
    expect(next.payload).toMatchObject({ agentId: LMT_AGENT_ID, isTemporary: true });
  });

  it("clears the chips when the project changes after an answer (C15)", async () => {
    const router = createMemoryRouter([{ path: "/app/:itemId/lmt/tracing", element: panel() }], {
      initialEntries: ["/app/p-1/lmt/tracing"],
    });
    const user = userEvent.setup();
    render(<RouterProvider router={router} />);
    const first = await sendAndWait(user, "Q1");
    await push(
      first,
      conversationCreated("c1") + llmAnswer("A1") + endOfStream() + smartSuggestions(["Chip"]),
    );
    expect(await screen.findByRole("button", { name: "Chip" })).toBeTruthy();
    await act(async () => {
      await router.navigate("/app/p-2/lmt/tracing");
    });
    expect(screen.queryByRole("button", { name: "Chip" })).toBeNull();
    expect(h.cancel).not.toHaveBeenCalled();
  });

  it.each([
    ["inside streamingResponse (D6)", usageLimitFrame()],
    ["at the root", rootUsageLimitFrame()],
  ])(
    "shows the credits message and link for a usage-limit frame %s (H11, D3)",
    async (_label, frame) => {
      const user = userEvent.setup();
      renderPanel();
      const call = await sendAndWait(user, "Q");
      await push(call, conversationCreated() + frame);
      expect(await screen.findByText(TEXT.credits)).toBeTruthy();
      const link = screen.getByRole("link", { name: TEXT.openCredits });
      expect(link.getAttribute("href")).toBe("/app/p-1/ai-credits");
      expect(screen.queryByText(/Unit raw usage error/)).toBeNull();
      await expectTurnEnded();
    },
  );

  it("shows the credits message and link when the request is refused for usage limit (H11)", async () => {
    h.streamCompletion.mockRejectedValueOnce(
      new HttpError(402, { errors: { category: "usage_limit", error: "raw" } }),
    );
    const user = userEvent.setup();
    renderPanel();
    await user.type(textarea(), "Q");
    await user.keyboard("{Enter}");
    expect(await screen.findByText(TEXT.credits)).toBeTruthy();
    expect(screen.getByRole("link", { name: TEXT.openCredits }).getAttribute("href")).toBe(
      "/app/p-1/ai-credits",
    );
    expect(screen.queryByText(TEXT.generic)).toBeNull();
  });

  it("marks the status line as a polite one-line live region (§4.3, T2)", async () => {
    const user = userEvent.setup();
    renderPanel();
    const call = await sendAndWait(user, "Q");
    await push(call, toolCallStarted("GetTraces"));
    const status = await screen.findByRole("status");
    expect(status.className).toContain("min-w-0");
    expect(status.querySelector(".truncate")?.textContent).toBe(TEXT.traces);
    await push(call, llmAnswer("Streaming"));
    const message = await screen.findByText("Streaming");
    expect(message.closest("[role='status'],output,[aria-live]")).toBeNull();
  });

  it("does not send an empty or whitespace-only message", async () => {
    const user = userEvent.setup();
    renderPanel();
    await user.type(textarea(), "   ");
    await user.keyboard("{Enter}");
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 10));
    });
    expect(h.streamCompletion).not.toHaveBeenCalled();
  });
});
