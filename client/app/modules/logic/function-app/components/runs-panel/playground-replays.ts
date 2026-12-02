import type { ICallInput } from "@/modules/logic/function-app/hooks/use-function-call";

/**
 * The calls the Playground sent, by request id, so a run in the Runs panel can be sent again from the browser
 * ("Run again" shows only for these). The Playground calls `rememberPlaygroundCall` after each call; runs from
 * other callers are not here, so they have no "Run again".
 */
export interface IPlaygroundCall {
  functionId: string;
  input: ICallInput;
}

const STORAGE_KEY = "functions.playground-calls";
const MAX_CALLS = 50;

const read = (): Record<string, IPlaygroundCall> => {
  try {
    const text = globalThis.sessionStorage?.getItem(STORAGE_KEY);
    return text ? (JSON.parse(text) as Record<string, IPlaygroundCall>) : {};
  } catch {
    return {};
  }
};

export const rememberPlaygroundCall = (requestId: string | null | undefined, call: IPlaygroundCall) => {
  if (!requestId) return;
  const calls = { ...read(), [requestId]: call };
  const ids = Object.keys(calls);
  ids.slice(0, Math.max(0, ids.length - MAX_CALLS)).forEach((id) => delete calls[id]);
  try {
    globalThis.sessionStorage?.setItem(STORAGE_KEY, JSON.stringify(calls));
  } catch {
    // Storage full or blocked: the run just has no "Run again".
  }
};

export const playgroundCallOf = (requestId: string): IPlaygroundCall | null => read()[requestId] ?? null;
