import fs from "fs";
import path from "path";
import type { Page } from "@playwright/test";
import { openNamedProjectDashboard } from "./create-and-delete-project";
import { persistSuiteSession } from "./localization-helpers";
import { readLocalizationProject } from "./localization-project";
import { loginAfterSessionEnded } from "./login-helper";

/**
 * The localization suite runs on the unified console since the repo merge (d7b38645, suite moved in PR #30
 * 3ca016a8), and so inherits the console's session handling that e2e/support/session-lifecycle.ts describes:
 * the genesis-os silent token refresh cannot renew the 300 s access token, so a saved session that outlives
 * it ends on the project guard ("Couldn't return to the console" / "Your session has ended") the next time
 * a test opens a project route. On dev-os the whole suite cascaded on that screen from the third or fourth
 * test (drift-loc-r2, r4, r5). Same mitigation as the os folder: before a test starts, a saved session
 * older than the interval is replaced by a fresh OIDC login with the shared project reopened.
 */
const SESSION_META_PATH = path.resolve(__dirname, "../fixtures/localization-session-meta.json");

// Same interval as e2e/support/session-lifecycle.ts (dev access token: 300 s).
const DEFAULT_REFRESH_INTERVAL_MS = 180_000;

function refreshIntervalMs(): number {
  const configured = Number(process.env.E2E_SESSION_REFRESH_INTERVAL_MS);
  return Number.isFinite(configured) && configured > 0 ? configured : DEFAULT_REFRESH_INTERVAL_MS;
}

function readRefreshedAt(): number | null {
  if (!fs.existsSync(SESSION_META_PATH)) return null;
  try {
    const parsed = JSON.parse(fs.readFileSync(SESSION_META_PATH, "utf8")) as {
      refreshedAt?: unknown;
    };
    return typeof parsed.refreshedAt === "number" ? parsed.refreshedAt : null;
  } catch {
    return null;
  }
}

/** Call right after a fresh login whose session was saved (suite setup, or a refresh below). */
export function resetSessionRefreshClock() {
  fs.mkdirSync(path.dirname(SESSION_META_PATH), { recursive: true });
  fs.writeFileSync(SESSION_META_PATH, JSON.stringify({ refreshedAt: Date.now() }, null, 2));
}

/**
 * Marks the saved suite session as unusable, so the next localization test signs in afresh. auth/login.spec
 * logs the same account out, which ends the session localization-setup saved (drift-loc-r6: the first
 * feature test after it landed on /login; drift-loc-r2: on "Couldn't return to the console").
 */
export function markSuiteSessionStale() {
  if (fs.existsSync(SESSION_META_PATH)) fs.unlinkSync(SESSION_META_PATH);
}

export function isSuiteSessionStale(): boolean {
  const refreshedAt = readRefreshedAt();
  return refreshedAt === null || Date.now() - refreshedAt >= refreshIntervalMs();
}

/** Fresh OIDC login, reopen the shared project, save the session for the following tests. */
export async function refreshSuiteSession(page: Page): Promise<void> {
  const fixture = readLocalizationProject();
  if (!fixture?.projectName) return; // localization-setup has not run: nothing to reopen

  await loginAfterSessionEnded(page);
  await openNamedProjectDashboard(page, fixture.projectName, {
    dashboardUrl: fixture.dashboardUrl,
  });
  await persistSuiteSession(page);
  resetSessionRefreshClock();
}

export async function refreshSuiteSessionIfStale(page: Page): Promise<void> {
  if (!isSuiteSessionStale()) return;
  await refreshSuiteSession(page);
}
