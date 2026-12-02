/** Small per-viewer choices of the Playground. Every storage call may fail (private window, blocked): defaults then. */

const CONFIRM_KEY = "fn-playground-confirmed";
const SPLIT_KEY = (userId: string | null) => `fn-playground-split:${userId ?? "anonymous"}`;

export const SPLIT_MIN = 20;
export const SPLIT_MAX = 80;
export const SPLIT_DEFAULT = 45;

/** True when the viewer said "do not ask again" for live calls in this browser session. */
export const isLiveCallConfirmed = (tenantKey: string) => {
  try {
    return globalThis.sessionStorage.getItem(`${CONFIRM_KEY}:${tenantKey}`) === "1";
  } catch {
    return false;
  }
};

export const rememberLiveCallConfirmed = (tenantKey: string) => {
  try {
    globalThis.sessionStorage.setItem(`${CONFIRM_KEY}:${tenantKey}`, "1");
  } catch {
    // Asked again next time.
  }
};

const clampSplit = (value: number) => Math.min(SPLIT_MAX, Math.max(SPLIT_MIN, Math.round(value)));

/** Height of the request part, in % of the work area. */
export const loadSplit = (userId: string | null) => {
  try {
    const value = Number(globalThis.localStorage.getItem(SPLIT_KEY(userId)));
    return Number.isFinite(value) && value > 0 ? clampSplit(value) : SPLIT_DEFAULT;
  } catch {
    return SPLIT_DEFAULT;
  }
};

export const saveSplit = (userId: string | null, value: number) => {
  try {
    globalThis.localStorage.setItem(SPLIT_KEY(userId), String(clampSplit(value)));
  } catch {
    // Default next time.
  }
};

export { clampSplit };
