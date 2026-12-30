/** The Auth tab token: cleaning what is pasted, and a read-only look at a JWT payload (no signature check). */

import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";

const VARIABLE_ONLY = /^\{\{\s*([A-Za-z_][\w.-]{0,63})\s*\}\}$/;
const BEARER_PREFIX = /^bearer\s+/i;
const SECOND = 1000;
const MINUTE = 60;
const HOUR = 3600;
const DAY = 86400;

/** Pasted text made ready: line breaks and outer spaces gone, a leading "Bearer " (any letter case) removed. */
export const normalizeToken = (raw: string): string => raw.replaceAll(/[\r\n]/g, "").trim().replace(BEARER_PREFIX, "").trim();

/** The name when the whole token is one `{{name}}`, else null. */
export const tokenVariable = (token: string): string | null => VARIABLE_ONLY.exec(token.trim())?.[1] ?? null;

export interface IJwtSummary {
  user: string | null;
  tenantId: string | null;
  /** Seconds since 1970, or null. */
  expiresAt: number | null;
  issuedAt: number | null;
}

const text = (value: unknown): string | null => (typeof value === "string" && value !== "" ? value : null);
const seconds = (value: unknown): number | null => (typeof value === "number" && Number.isFinite(value) ? value : null);

const decodePart = (part: string): unknown => {
  const base64 = part.replaceAll("-", "+").replaceAll("_", "/");
  const bytes = Uint8Array.from(atob(base64.padEnd(Math.ceil(base64.length / 4) * 4, "=")), (char) => char.codePointAt(0) ?? 0);
  return JSON.parse(new TextDecoder().decode(bytes));
};

/** What the payload says, or null when the text is not a JWT. The signature is not checked. */
export const decodeJwt = (token: string): IJwtSummary | null => {
  const parts = token.split(".");
  if (parts.length !== 3 || !/^[\w-]+$/.test(parts[0]) || !/^[\w-]+$/.test(parts[1]) || !/^[\w-]*$/.test(parts[2])) return null;
  try {
    decodePart(parts[0]);
    const payload = decodePart(parts[1]);
    if (typeof payload !== "object" || payload === null || Array.isArray(payload)) return null;
    const claims = payload as Record<string, unknown>;
    return {
      user: text(claims.email) ?? text(claims.sub),
      tenantId: text(claims.tenant_id),
      expiresAt: seconds(claims.exp),
      issuedAt: seconds(claims.iat),
    };
  } catch {
    return null;
  }
};

/** `5 min`, `2 h`, `3 d`: the gap between two moments, rounded down. */
export const shortSpan = (span: number): string => {
  const abs = Math.abs(span);
  if (abs >= DAY) return tStatic(FUNCTION_APP_MODULE, "PG.SPAN_DAYS", { count: Math.floor(abs / DAY) });
  if (abs >= HOUR) return tStatic(FUNCTION_APP_MODULE, "PG.SPAN_HOURS", { count: Math.floor(abs / HOUR) });
  return tStatic(FUNCTION_APP_MODULE, "PG.SPAN_MINUTES", { count: Math.max(1, Math.floor(abs / MINUTE)) });
};

/** Seconds left before the token ends (negative = already ended), or null when it has no end. */
export const secondsLeft = (summary: IJwtSummary, nowMs = Date.now()): number | null =>
  summary.expiresAt === null ? null : summary.expiresAt - Math.floor(nowMs / SECOND);

/** `2026-12-11 09:30 UTC`: same for every viewer, no locale. */
export const utcStamp = (epochSeconds: number): string => new Date(epochSeconds * SECOND).toISOString().slice(0, 16).replace("T", " ") + " UTC";

/** True when the token names a project and it is not this one. */
export const isOtherProject = (summary: IJwtSummary, tenantKey: string): boolean =>
  summary.tenantId !== null && tenantKey !== "" && summary.tenantId.toLowerCase() !== tenantKey.toLowerCase();
