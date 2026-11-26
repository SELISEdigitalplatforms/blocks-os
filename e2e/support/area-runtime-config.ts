import fs from "fs";
import path from "path";

/** The console's runtime config as the local Api serves it (written by `cd client && npm run build`). */
const SERVED_RUNTIME_CONFIG = path.resolve(
  __dirname,
  "../../server/src/Hosts/Api/wwwroot/runtime-config.js",
);

/**
 * Point one area of a locally served console at E2E_BASE_URL (global setup of the logic and
 * localization suites, carried over from their retired repositories).
 *
 * The host fills each area's `BLOCKS_<AREA>_BASE_URL` in the served runtime-config.js from the
 * `FrontendRuntime` section, which names the deployed host without a port. When the Api runs locally,
 * that area would send its API calls to the remote host, so this rewrites the value (or its
 * `__BLOCKS_<AREA>_BASE_URL__` placeholder) to E2E_BASE_URL. It is idempotent.
 *
 * Against a deployed host (dev-os) there is no local build, so it does nothing.
 */
export function patchServedAreaBaseUrl(key: string): void {
  const baseURL = process.env.E2E_BASE_URL;
  if (!baseURL) return; // the Playwright config already throws when unset

  let original: string;
  try {
    original = fs.readFileSync(SERVED_RUNTIME_CONFIG, "utf8");
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code !== "ENOENT") throw error;
    if (/localhost|127\.0\.0\.1|:5000/.test(baseURL)) {
      console.warn(
        `[e2e] runtime-config.js not found at ${SERVED_RUNTIME_CONFIG}; skipping the ${key} patch. ` +
          "Build the console first (cd client && npm run build).",
      );
    }
    return;
  }

  // A literal pattern over every area key; only the requested key is rewritten.
  const patched = original.replace(
    /\b(BLOCKS_[A-Z_]+_BASE_URL)(:\s*")([^"]*)(")/g,
    (match, name: string, separator: string, _value: string, quote: string) =>
      name === key ? `${name}${separator}${baseURL}${quote}` : match,
  );
  if (patched === original) return;

  fs.writeFileSync(SERVED_RUNTIME_CONFIG, patched);
  console.log(`[e2e] Patched ${key} -> "${baseURL}" in the served runtime-config.js.`);
}
