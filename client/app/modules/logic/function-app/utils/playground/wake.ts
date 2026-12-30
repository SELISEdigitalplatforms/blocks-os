import type { IPlaygroundAnswer } from "@/modules/logic/function-app/services/playground.service";

/** Total time the Playground keeps sending a call again while the functions wake up. */
export const WAKE_BUDGET_MS = 120_000;
const DEFAULT_RETRY_S = 5;
const MIN_RETRY_S = 1;
const MAX_RETRY_S = 30;

/** The stable code of a refusal body (`{ code }` or `{ error: { code } }`), or null. */
const codeOf = (body: string): string | null => {
  try {
    const parsed = JSON.parse(body) as { code?: unknown; error?: { code?: unknown } };
    const code = parsed.error?.code ?? parsed.code;
    return typeof code === "string" ? code : null;
  } catch {
    return null;
  }
};

/** The waker answered 503 `FN_WAKING`: the call never reached a function, so sending it again is safe. Only this answer retries. */
export const isWakingAnswer = (answer: IPlaygroundAnswer) => answer.status === 503 && codeOf(answer.body) === "FN_WAKING";

/** Seconds to wait before the next try: the `Retry-After` header (default 5), kept between 1 and 30. */
export const retryAfterSeconds = (headers: Record<string, string>) => {
  const value = Number.parseInt(headers["retry-after"] ?? "", 10);
  return Number.isFinite(value) ? Math.min(MAX_RETRY_S, Math.max(MIN_RETRY_S, value)) : DEFAULT_RETRY_S;
};

/** Waits `ms`; rejects at once when the signal aborts (Stop). */
export const abortableDelay = (ms: number, signal: AbortSignal) =>
  new Promise<void>((resolve, reject) => {
    if (signal.aborted) {
      reject(new DOMException("Aborted", "AbortError"));
      return;
    }
    const onAbort = () => {
      clearTimeout(timer);
      reject(new DOMException("Aborted", "AbortError"));
    };
    const timer = setTimeout(() => {
      signal.removeEventListener("abort", onAbort);
      resolve();
    }, ms);
    signal.addEventListener("abort", onAbort, { once: true });
  });
