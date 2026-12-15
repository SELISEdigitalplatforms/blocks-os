import { ICompletionFrame } from "@blocks-ai/types/agent.service.type";

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

/**
 * Reads one SSE block of the completion stream. Only `data:` lines count (the stream sends no
 * `event:` line); comment lines (`: connected`, `: keepalive`) and anything that is not a JSON
 * object give no frame. Never throws.
 */
const parseBlock = (block: string): ICompletionFrame | null => {
  const data = block
    .split("\n")
    .filter((line) => line.startsWith("data:"))
    .map((line) => {
      const value = line.slice("data:".length);
      return value.startsWith(" ") ? value.slice(1) : value;
    })
    .join("\n");
  if (data.trim() === "") return null;
  try {
    const parsed: unknown = JSON.parse(data);
    return isRecord(parsed) ? (parsed as ICompletionFrame) : null;
  } catch {
    return null;
  }
};

/**
 * Splits the decoded text received so far into complete frames. `remaining` is only the trailing
 * block that has not been terminated by a blank line yet, so the caller keeps nothing else.
 */
export const parseCompletionBuffer = (
  buffer: string,
): { frames: ICompletionFrame[]; remaining: string } => {
  const blocks = buffer.replaceAll("\r\n", "\n").split("\n\n");
  const remaining = blocks.pop() ?? "";
  const frames: ICompletionFrame[] = [];
  for (const block of blocks) {
    const frame = parseBlock(block);
    if (frame) frames.push(frame);
  }
  return { frames, remaining };
};

/** The frame's type: `streamingResponse.type` first, else the root `type`, upper-cased. */
export const frameType = (frame: ICompletionFrame): string => {
  const nested = frame.streamingResponse?.type;
  const type = typeof nested === "string" ? nested : frame.type;
  return typeof type === "string" ? type.toUpperCase() : "";
};
