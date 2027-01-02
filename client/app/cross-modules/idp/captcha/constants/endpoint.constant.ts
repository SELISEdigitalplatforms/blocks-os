// ─── Captcha endpoints (captcha.service) ────────────────────────────────────

const BASE = "/api/captcha";

export const CAPTCHA_ENDPOINTS = {
  SAVE: `${BASE}/save`,
  LIST: `${BASE}/list`,
  GET: (id: string) => `${BASE}/get/${id}`,
  DELETE: (id: string) => `${BASE}/delete/${id}`,
} as const;

// ─── reCAPTCHA v3 endpoints (captcha-v3.service) ────────────────────────────

const V3_BASE = "/api/os/captcha-v3";

/** One set of v3 settings per environment, so no address carries an id. */
export const CAPTCHA_V3_ENDPOINTS = {
  GET: `${V3_BASE}/get`,
  SAVE: `${V3_BASE}/save`,
  DELETE: `${V3_BASE}/delete`,
} as const;
