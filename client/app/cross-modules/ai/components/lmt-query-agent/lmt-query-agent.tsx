import React, { Fragment, useCallback, useEffect, useRef, useState } from "react";
import { Bot, X } from "lucide-react";
import { useParams } from "react-router";
import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";
import { useLmtAgentCompletion } from "@blocks-ai/hooks/use-agent";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import {
  lmtQueryAgentFormDefaultValue,
  LmtQueryAgentForm,
  createLmtQueryAgentSchema,
  generateMessageId,
  getTimestampOrNow,
  mapCompletionFrame,
  buildCompletionPayload,
  isClientHttpError,
  isUsageLimitHttpError,
  CompletionAction,
  LMT_STATUS_KEYS,
} from "./utils";
import { LMTQueryAgentChatItem } from "./lmt-query-agent-chat-item";
import { LMTQueryAgentChatInput } from "./lmt-query-agent-chat-input";
import { EmptyConversations } from "@blocks-ai/shared/components/chat/empty-conversation/empty-conversation";
import { ChatItemSuggestions } from "@blocks-ai/shared/components/chat/chat-item-suggestions/chat-item-suggestions";
import { ChatEventMessage } from "@blocks-ai/shared/utils/chat-event-messages";
import { parseCompletionBuffer } from "@blocks-ai/shared/utils/parse-completion-sse";
import { ICompletionFrame } from "@blocks-ai/types/agent.service.type";
import { useT } from "@seliseblocks/genesis-os";
import { cn } from "@/lib/utils";
interface ConversationMessage {
  type: "bot" | "human";
  message: string;
  time: string;
  id: string;
  streaming?: boolean;
  stopped?: boolean;
  creditsLink?: boolean;
}
interface LMTQueryAgentProps {
  agentName: string;
  onClose?: () => void;
  questions?: string[];
  description?: string;
}
/** The status line shows either an `os.ai` key or a preamble moved out of the answer (D1). */
type AgentStatus = { key: string } | { text: string };

/** One sent message and its stream. Mutable on purpose: frames arrive faster than renders. */
interface Turn {
  userMessageId: string;
  abort: AbortController;
  reader: ReadableStreamDefaultReader<Uint8Array> | null;
  sentWithConversation: boolean;
  ended: boolean;
  normalEnd: boolean;
  /** Answer text of this turn is in the conversation (a moved preamble does not count). */
  gotText: boolean;
  botMessageId: string | null;
  /** Text of the current answer segment. */
  segmentText: string;
  /** Text of the held first segment. */
  heldText: string;
  completedSegments: number;
  /** The first segment ended and waits for the next deciding frame (D1). */
  heldSegment: boolean;
  /** The next chunk starts a new segment in the same message. */
  separatorPending: boolean;
}

/** How a turn ended, and the bot message (an `os.ai` key) shown for it, if any. */
interface TurnEnd {
  notice?: string;
  stopped?: boolean;
  creditsLink?: boolean;
  normal?: boolean;
}

const createTurn = (sentWithConversation: boolean): Turn => ({
  userMessageId: crypto.randomUUID(),
  abort: new AbortController(),
  reader: null,
  sentWithConversation,
  ended: false,
  normalEnd: false,
  gotText: false,
  botMessageId: null,
  segmentText: "",
  heldText: "",
  completedSegments: 0,
  heldSegment: false,
  separatorPending: false,
});

const stopReading = (turn: Turn) => {
  turn.abort.abort();
  turn.reader?.cancel().catch(() => {});
};

const appendBotText = (
  messages: ConversationMessage[],
  id: string,
  text: string,
): ConversationMessage[] => {
  if (!messages.some((item) => item.id === id)) {
    return [
      ...messages,
      { type: "bot", id, message: text, streaming: true, time: getTimestampOrNow(undefined) },
    ];
  }
  return messages.map((item) =>
    item.id === id ? { ...item, message: item.message + text } : item,
  );
};

const closeBotMessage = (
  messages: ConversationMessage[],
  id: string | null,
  stopped: boolean,
): ConversationMessage[] =>
  messages.map((item) =>
    item.id === id ? { ...item, streaming: false, stopped: stopped || item.stopped } : item,
  );

const STOPPED_KEY = "LMT_QUERY_AGENT.STOPPED";
const GENERIC_ERROR_KEY = "LMT_QUERY_AGENT.SOMETHING_WENT_WRONG_PLEASE_TRY";
const CREDITS_END: TurnEnd = { notice: "LMT_QUERY_AGENT.CREDITS_EXHAUSTED", creditsLink: true };

export const LMTQueryAgent: React.FC<LMTQueryAgentProps> = ({
  agentName,
  onClose,
  questions,
  description,
}) => {
  const { t } = useT("os.ai");
  const { itemId } = useParams();
  const [isThinking, setIsThinking] = useState<boolean>(false);
  const [conversations, setConversations] = useState<ConversationMessage[]>([]);
  const [suggestions, setSuggestions] = useState<string[]>([]);
  const [status, setStatus] = useState<AgentStatus | null>(null);
  const containerRef = useRef<HTMLDivElement>(null);
  const textareaRef = useRef<HTMLTextAreaElement>(null);
  const conversationIdRef = useRef<string | null>(null);
  const turnRef = useRef<Turn | null>(null);
  const pendingTextRef = useRef("");
  const frameRef = useRef<number | null>(null);
  const statusShownRef = useRef(false);
  const { streamCompletion, cancel } = useLmtAgentCompletion();
  const form = useForm<LmtQueryAgentForm>({
    defaultValues: lmtQueryAgentFormDefaultValue,
    resolver: zodResolver(createLmtQueryAgentSchema()),
  });
  const addMessage = useCallback(
    (type: ConversationMessage["type"], message: string, extra?: Partial<ConversationMessage>) => {
      setConversations((prev) => [
        ...prev,
        {
          type,
          message,
          time: getTimestampOrNow(undefined),
          id: generateMessageId(type),
          ...extra,
        },
      ]);
    },
    [],
  );
  const showStatus = useCallback((next: AgentStatus | null) => {
    statusShownRef.current = next !== null;
    setStatus(next);
  }, []);
  // P1: chunks between two animation frames are applied in one state update.
  const flushText = useCallback((turn: Turn) => {
    if (frameRef.current !== null) {
      cancelAnimationFrame(frameRef.current);
      frameRef.current = null;
    }
    const text = pendingTextRef.current;
    const id = turn.botMessageId;
    pendingTextRef.current = "";
    if (!text || !id) return;
    setConversations((prev) => appendBotText(prev, id, text));
  }, []);
  const scheduleFlush = useCallback(
    (turn: Turn) => {
      if (frameRef.current !== null) return;
      frameRef.current = requestAnimationFrame(() => {
        frameRef.current = null;
        flushText(turn);
      });
    },
    [flushText],
  );
  const finishTurn = useCallback(
    (turn: Turn, end: TurnEnd) => {
      turn.ended = true;
      turn.normalEnd = end.normal === true;
      turn.heldSegment = false;
      flushText(turn);
      setConversations((prev) => closeBotMessage(prev, turn.botMessageId, end.stopped === true));
      if (end.stopped && !turn.gotText) addMessage("bot", t(STOPPED_KEY));
      if (end.notice) addMessage("bot", t(end.notice), { creditsLink: end.creditsLink });
      showStatus(null);
      setIsThinking(false);
    },
    [addMessage, flushText, showStatus, t],
  );
  const appendText = useCallback(
    (turn: Turn, chunk: string) => {
      if (chunk === "") return;
      if (!turn.botMessageId) turn.botMessageId = generateMessageId("bot");
      pendingTextRef.current += turn.separatorPending ? `\n\n${chunk}` : chunk;
      turn.separatorPending = false;
      turn.heldSegment = false;
      turn.segmentText += chunk;
      turn.gotText = true;
      if (statusShownRef.current) showStatus(null);
      scheduleFlush(turn);
    },
    [scheduleFlush, showStatus],
  );
  const endSegment = useCallback((turn: Turn) => {
    if (turn.segmentText === "") return;
    if (turn.completedSegments === 0) {
      turn.heldSegment = true;
      turn.heldText = turn.segmentText;
    }
    turn.completedSegments += 1;
    turn.separatorPending = true;
    turn.segmentText = "";
  }, []);
  // D1: the held first segment was a preamble. It becomes the status line and leaves the answer.
  const movePreamble = useCallback(
    (turn: Turn) => {
      const preamble = turn.heldText.trim();
      const id = turn.botMessageId;
      if (frameRef.current !== null) cancelAnimationFrame(frameRef.current);
      frameRef.current = null;
      pendingTextRef.current = "";
      setConversations((prev) => prev.filter((item) => item.id !== id));
      Object.assign(turn, {
        botMessageId: null,
        gotText: false,
        heldSegment: false,
        separatorPending: false,
        heldText: "",
      });
      showStatus(preamble === "" ? { key: LMT_STATUS_KEYS.THINKING } : { text: preamble });
    },
    [showStatus],
  );
  const handleAction = useCallback(
    (turn: Turn, action: CompletionAction) => {
      switch (action.kind) {
        case "conversation":
          if (action.conversationId) conversationIdRef.current = action.conversationId;
          showStatus({ key: LMT_STATUS_KEYS.THINKING });
          break;
        case "thinking":
          showStatus({ key: LMT_STATUS_KEYS.THINKING });
          break;
        case "text":
          appendText(turn, action.text);
          break;
        case "segmentEnd":
          endSegment(turn);
          break;
        case "tool":
          if (turn.heldSegment) movePreamble(turn);
          else showStatus({ key: action.statusKey });
          break;
        case "end":
          finishTurn(turn, {
            normal: true,
            notice: turn.gotText ? undefined : "LMT_QUERY_AGENT.NO_ANSWER",
          });
          break;
        case "actionNeeded":
          finishTurn(turn, { notice: "LMT_QUERY_AGENT.ACTION_NOT_AVAILABLE" });
          break;
        case "cancelled":
          finishTurn(turn, { stopped: true });
          break;
        case "error":
          finishTurn(
            turn,
            action.usageLimit ? CREDITS_END : { notice: "LMT_QUERY_AGENT.AGENT_ERROR" },
          );
          break;
        default:
          break;
      }
    },
    [appendText, endSegment, finishTurn, movePreamble, showStatus],
  );
  const handleFrame = useCallback(
    (turn: Turn, frame: ICompletionFrame) => {
      const action = mapCompletionFrame(frame);
      if (!turn.ended) {
        handleAction(turn, action);
      } else if (action.kind === "suggestions" && turn.normalEnd) {
        // T3: only this turn's suggestions after its normal END_OF_STREAM become chips.
        setSuggestions(action.suggestions);
      }
    },
    [handleAction],
  );
  const readTurn = useCallback(
    async (turn: Turn, stream: ReadableStream<Uint8Array>) => {
      const reader = stream.getReader();
      turn.reader = reader;
      const decoder = new TextDecoder();
      let buffer = "";
      let done = false;
      while (!done) {
        const chunk = await reader.read();
        done = chunk.done;
        buffer += done ? decoder.decode() : decoder.decode(chunk.value, { stream: true });
        // At the end, a last frame without its blank line still counts.
        const { frames, remaining } = parseCompletionBuffer(done ? `${buffer}\n\n` : buffer);
        buffer = remaining;
        for (const frame of frames) {
          if (turn.abort.signal.aborted) return;
          handleFrame(turn, frame);
        }
      }
      if (!turn.ended && !turn.abort.signal.aborted) {
        finishTurn(turn, { notice: "LMT_QUERY_AGENT.INTERRUPTED" });
      }
    },
    [finishTurn, handleFrame],
  );
  const handleTurnError = useCallback(
    (turn: Turn, error: unknown) => {
      // C1: a Stop, unmount or newer message aborted this turn; whatever was thrown, say nothing.
      if (turn.abort.signal.aborted || turn.ended) return;
      // C7: the temporary conversation is gone or refused; the next message starts a new one.
      if (turn.sentWithConversation && isClientHttpError(error)) conversationIdRef.current = null;
      finishTurn(turn, isUsageLimitHttpError(error) ? CREDITS_END : { notice: GENERIC_ERROR_KEY });
    },
    [finishTurn],
  );
  const handleSubmit = useCallback(
    async (formData: LmtQueryAgentForm) => {
      if (turnRef.current && !turnRef.current.ended) return;
      const parsed = createLmtQueryAgentSchema().safeParse(formData);
      if (!parsed.success) return;
      const content = parsed.data.query;
      // T3: a finished turn may still be streaming its suggestions; drop it without a cancel.
      if (turnRef.current) stopReading(turnRef.current);
      const conversationId = conversationIdRef.current;
      const turn = createTurn(conversationId !== null);
      turnRef.current = turn;
      addMessage("human", content);
      form.reset();
      setSuggestions([]);
      setIsThinking(true);
      showStatus({ key: "LMT_QUERY_AGENT.SENDING" });
      try {
        const payload = buildCompletionPayload(content, turn.userMessageId, conversationId);
        const stream = await streamCompletion(payload, turn.abort.signal);
        await readTurn(turn, stream);
      } catch (error) {
        handleTurnError(turn, error);
      }
    },
    [addMessage, form, handleTurnError, readTurn, showStatus, streamCompletion],
  );
  // Stop steps 1-2: cancel on the server when the conversation is known, then abort the stream.
  const abortTurn = useCallback(
    (turn: Turn) => {
      const conversationId = conversationIdRef.current;
      if (conversationId) {
        cancel({ conversationId, userMessageId: turn.userMessageId }).catch(() => {});
      }
      stopReading(turn);
    },
    [cancel],
  );
  const handleStop = useCallback(() => {
    const turn = turnRef.current;
    if (!turn || turn.ended) return;
    abortTurn(turn);
    finishTurn(turn, { stopped: true });
  }, [abortTurn, finishTurn]);
  const handleKeyDown = useCallback(
    (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
      if (e.key === "Enter" && !e.shiftKey) {
        e.preventDefault();
        form.handleSubmit(handleSubmit)();
      }
    },
    [form, handleSubmit],
  );
  // C4: closing the panel aborts the stream and cancels a turn that has not ended.
  useEffect(
    () => () => {
      const turn = turnRef.current;
      if (frameRef.current !== null) cancelAnimationFrame(frameRef.current);
      if (!turn) return;
      if (turn.ended) stopReading(turn);
      else abortTurn(turn);
    },
    [abortTurn],
  );
  // C15: another project ends the active turn silently and starts a new conversation.
  const projectRef = useRef(itemId);
  useEffect(() => {
    if (projectRef.current === itemId) return;
    projectRef.current = itemId;
    const turn = turnRef.current;
    if (turn?.ended) {
      // The finished turn's late suggestions belong to the old project.
      stopReading(turn);
    } else if (turn) {
      abortTurn(turn);
      finishTurn(turn, {});
    }
    conversationIdRef.current = null;
    setSuggestions([]);
  }, [abortTurn, finishTurn, itemId]);
  // K3/T6: whenever a turn ends, the textarea (enabled again) gets the focus back.
  const wasThinkingRef = useRef(false);
  useEffect(() => {
    if (wasThinkingRef.current && !isThinking) textareaRef.current?.focus();
    wasThinkingRef.current = isThinking;
  }, [isThinking]);
  useEffect(() => {
    const container = containerRef.current;
    if (!container) return;
    container.scrollTo({ top: container.scrollHeight, behavior: "smooth" });
  }, [conversations, isThinking]);
  let statusText: string | null = null;
  if (status) statusText = "key" in status ? t(status.key) : status.text;
  return (
    <div className="flex h-full w-full flex-col items-start">
      <Card className="sticky top-0 z-10 flex w-full shrink-0 flex-row items-center justify-between rounded-none border-b border-border/50 bg-background/80 px-6 py-4 shadow-[0_2px_8px_-2px_rgba(0,0,0,0.1)] backdrop-blur-xl">
        <div className="flex items-center gap-2">
          <div className="rounded-sm bg-blocks-primary-25 px-1 py-0.5">
            <Bot className="aspect-square w-5" aria-hidden="true" />
          </div>
          <h1 className="text-lg font-semibold text-high-emphasis">{agentName}</h1>
        </div>
        {onClose && (
          <Button
            type="button"
            size="icon"
            variant="ghost"
            onClick={onClose}
            className="rounded-full hover:bg-muted/50"
          >
            <X className="h-4 w-4" />
          </Button>
        )}
      </Card>
      <div
        ref={containerRef}
        className="flex min-h-0 w-full flex-1 flex-col gap-8 overflow-y-auto border-l border-r px-6 py-2 pb-1.5 text-base font-normal"
        style={{ scrollbarWidth: "none", msOverflowStyle: "none" } as React.CSSProperties}
      >
        {conversations.length === 0 && (
          <EmptyConversations
            queries={questions}
            onSelect={(question) => handleSubmit({ query: question.trim() })}
            description={description}
          />
        )}
        {conversations.length > 0 &&
          conversations.map((item, index) => (
            <Fragment key={item.id}>
              <LMTQueryAgentChatItem {...item} />
              {index === conversations.length - 1 &&
                item.type === "bot" &&
                suggestions.length > 0 && (
                  <ChatItemSuggestions
                    suggestions={suggestions}
                    onSelect={(suggestion) => handleSubmit({ query: suggestion })}
                  />
                )}
            </Fragment>
          ))}
        {isThinking && (
          <div className={cn("flex min-w-0 flex-col gap-3", statusText && "mb-6")}>
            <ChatEventMessage message={statusText ?? ""} />
          </div>
        )}
      </div>
      <LMTQueryAgentChatInput
        ref={textareaRef}
        form={form}
        isThinking={isThinking}
        onSubmit={handleSubmit}
        onKeyDown={handleKeyDown}
        onStop={handleStop}
      />
    </div>
  );
};
