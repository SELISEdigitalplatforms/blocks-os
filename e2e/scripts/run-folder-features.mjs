/**
 * Shared runner for the suite folders with their own playwright.config.ts (logic, localization).
 * Runs the given features' specs in order with that folder's config and `--max-failures=1`, as the
 * retired repositories' run-e2e.mjs did. Extra CLI args are forwarded to Playwright.
 */
import { spawnSync } from "node:child_process";
import { createRequire } from "node:module";
import path from "node:path";
import { fileURLToPath } from "node:url";

const require = createRequire(import.meta.url);

/**
 * @param {string} runnerUrl `import.meta.url` of the folder's run-e2e.mjs
 * @param {{ id: string, name: string, spec: string }[]} features
 */
export function runFolderFeatures(runnerUrl, features) {
  const folder = path.dirname(fileURLToPath(runnerUrl));

  if (features.length === 0) {
    console.error("[e2e] No features enabled. Edit features.mjs or set E2E_FEATURES.");
    process.exit(1);
  }

  console.log(`[e2e] Running ${features.length} feature(s) in order:`);
  for (const feature of features) {
    console.log(`  - ${feature.id}: ${feature.name}`);
  }

  // Playwright's own CLI script with the current node binary (no `npx`, no shell), as ../run-e2e.mjs does.
  const playwrightCli = require.resolve("@playwright/test/cli");
  const result = spawnSync(
    process.execPath,
    [
      playwrightCli,
      "test",
      "--config",
      path.join(folder, "playwright.config.ts"),
      ...process.argv.slice(2),
      ...features.map((feature) => feature.spec),
      "--max-failures=1",
    ],
    { cwd: folder, stdio: "inherit", env: process.env },
  );

  if (result.error) {
    console.error(`[e2e] Could not start Playwright: ${result.error.message}`);
  }
  process.exit(result.status ?? 1);
}
