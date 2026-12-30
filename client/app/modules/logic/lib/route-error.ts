/** Errors a stale or failed lazy chunk throws (a deploy replaced the file the open tab still points at). */
const CHUNK_ERROR = /dynamically imported module|importing a module script failed|loading chunk|loading css chunk/i;

const messageOf = (error: unknown): string => {
  if (error instanceof Error) return error.message;
  return typeof error === "string" ? error : "";
};

export const isChunkLoadError = (error: unknown): boolean => CHUNK_ERROR.test(messageOf(error));

export const RELOAD_STAMP_KEY = "logic:chunk-reload-at";
/** One automatic reload per this window; a second chunk error inside it shows the message instead (no reload loop). */
export const RELOAD_WINDOW_MS = 30_000;

/**
 * True once per window: the caller reloads the page to fetch the new chunks. Storage that is blocked gives false, so a
 * browser that cannot remember the reload never loops.
 */
export const claimChunkReload = (now = Date.now()): boolean => {
  try {
    const last = Number(globalThis.sessionStorage.getItem(RELOAD_STAMP_KEY) ?? 0);
    if (now - last < RELOAD_WINDOW_MS) return false;
    globalThis.sessionStorage.setItem(RELOAD_STAMP_KEY, String(now));
    return true;
  } catch {
    return false;
  }
};
