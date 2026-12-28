import fs from "fs";
import path from "path";
import { assertE2eHostResolvable } from "./support/navigation";
import { acquireRunLock } from "./support/run-lock";

/** The file's text, or null when it does not exist. */
function readIfExists(file: string): string | null {
  try {
    return fs.readFileSync(file, "utf8");
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === "ENOENT") return null;
    throw error;
  }
}

/**
 * Point the locally-served Blocks OS at itself (:5000), not the remote dev host.
 *
 * The built index.html carries runtime config in `window.__BLOCKS_ENV__`. The
 * .NET host bakes `BLOCKS_OS_BASE_URL` from the Mongo `blocks-secret-os` secret,
 * which is the deployed host WITHOUT a port (https://dev-os.blocksdevelopers.com).
 * When we run OS locally on :5000, the SPA would then send its API calls (e.g.
 * /api/Project/Gets) to the remote dev server, so the console shows no local
 * data. This patches the served index.html so BLOCKS_OS_BASE_URL === E2E_BASE_URL.
 *
 * Idempotent and order-independent: it rewrites the concrete value (or the
 * `__BLOCKS_OS_BASE_URL__` placeholder), so it holds whether it runs before or
 * after the host's own startup replacement. Because the command in
 * the suite targets an already-running Api (no FE rebuild here), nothing overwrites it.
 */
export default async function globalSetup() {
  // First — refuse to start if another e2e invocation is already running
  // against the same shared project (see support/run-lock.ts for why).
  acquireRunLock();

  const baseURL = process.env.E2E_BASE_URL;
  if (!baseURL) return; // playwright.config.ts already throws when unset

  await assertE2eHostResolvable();

  const indexHtml = path.resolve(__dirname, "../server/src/Hosts/Api/wwwroot/index.html");
  const original = readIfExists(indexHtml);
  if (original === null) {
    const isLocalTarget = /localhost|127\.0\.0\.1|:5000/.test(baseURL);
    if (isLocalTarget) {
      console.warn(
        `[e2e] index.html not found at ${indexHtml} — skipping BLOCKS_OS_BASE_URL patch. ` +
          `Build the FE first (cd client && npm run build, or the deploy Dockerfile.api node stage).`,
      );
    }
    return;
  }

  const patched = original.replace(/(BLOCKS_OS_BASE_URL:\s*")([^"]*)(")/g, `$1${baseURL}$3`);

  if (patched === original) {
    console.log(`[e2e] BLOCKS_OS_BASE_URL already "${baseURL}" — no patch needed.`);
    return;
  }

  fs.writeFileSync(indexHtml, patched);
  console.log(`[e2e] Patched BLOCKS_OS_BASE_URL -> "${baseURL}" in served index.html.`);
}
