/**
 * The checkout key travels only in the link's fragment (`#k=<key>`). The payment provider sends the customer back to the
 * page WITHOUT it, so the page keeps it for the tab's lifetime (sessionStorage, per session id) and takes it out of the
 * address bar.
 */
const STORAGE_PREFIX = "blocks.billing-checkout.key.";

const storage = (): Storage | null => {
  try {
    return globalThis.sessionStorage ?? null;
  } catch {
    return null;
  }
};

/** The `k` of a `#k=…` fragment, or null. */
export const keyFromHash = (hash: string): string | null => {
  const params = new URLSearchParams(hash.replace(/^#/, ""));
  const key = params.get("k")?.trim();
  return key ? key : null;
};

export const rememberCheckoutKey = (sessionId: string, key: string) => {
  storage()?.setItem(STORAGE_PREFIX + sessionId, key);
};

export const recalledCheckoutKey = (sessionId: string): string | null =>
  storage()?.getItem(STORAGE_PREFIX + sessionId) ?? null;

export const forgetCheckoutKey = (sessionId: string) => {
  storage()?.removeItem(STORAGE_PREFIX + sessionId);
};

/**
 * The session's key: from the fragment (kept, and removed from the address bar), else the one kept for this tab.
 */
export const resolveCheckoutKey = (sessionId: string): string | null => {
  const location = globalThis.window?.location;
  const fromHash = location ? keyFromHash(location.hash) : null;
  if (fromHash) {
    rememberCheckoutKey(sessionId, fromHash);
    try {
      globalThis.history?.replaceState(
        globalThis.history.state,
        "",
        location!.pathname + location!.search,
      );
    } catch {
      // Keeping the fragment is harmless; the key is stored either way.
    }
    return fromHash;
  }
  return recalledCheckoutKey(sessionId);
};

/** A full-page navigation (to billing's checkout or the payment provider). Its own module so tests can replace it. */
export const navigateTo = (url: string) => {
  globalThis.window.location.assign(url);
};
