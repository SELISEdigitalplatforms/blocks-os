import { test as base, expect } from "@playwright/test"
import { markSuiteTestFailed } from "./run-outcome"

// Shared `test` for the whole suite. Specs import from here instead of
// "@playwright/test" so the headed-mode pause applies everywhere.
//
// Headed runs hold the browser open for a moment after each test finishes, so
// the end state is actually watchable instead of vanishing the instant the
// assertions pass. Headless runs (CI, plain `npm test`) are untouched.
//
//   E2E_PAUSE_MS=0      disable
//   E2E_PAUSE_MS=30000  hold longer
//   E2E_PAUSE_MS=3000 npm test   force it on in headless too

function pauseMs(isHeaded: boolean): number {
  const configured = process.env.E2E_PAUSE_MS

  if (configured !== undefined && configured !== "") {
    const parsed = Number(configured)
    return Number.isFinite(parsed) && parsed > 0 ? parsed : 0
  }

  return isHeaded ? 10_000 : 0
}

// Drift 70bcd8b6: the temporary merge announcement banner sits above the console until
// 2026-12-20 and pushes the workflow canvas down, so the canvas toolbar can cover the bottom
// node. Store a fresh dismissal before every page load (the app hides the banner for an hour
// after a dismissal), the same as a user pressing its close button.
const MERGE_BANNER_DISMISS_KEY = "blocks-merge-announcement-dismissed:after"

export const test = base.extend<{ pauseAfterEachTest: void; dismissMergeBanner: void }>({
  dismissMergeBanner: [
    async ({ context }, use) => {
      await context.addInitScript((key) => {
        try {
          localStorage.setItem(key, String(Date.now()))
        } catch {
          // Storage can be unavailable on about:blank; the banner only shows on the console.
        }
      }, MERGE_BANNER_DISMISS_KEY)
      await use()
    },
    { auto: true },
  ],
  pauseAfterEachTest: [
    async ({ page }, use, testInfo) => {
      const isHeaded = testInfo.project.use.headless === false
      const ms = pauseMs(isHeaded)

      if (ms > 0) testInfo.setTimeout(testInfo.timeout + ms)

      await use()

      if (testInfo.project.name === "logic") {
        if (testInfo.status !== "passed" && testInfo.status !== "skipped") {
          markSuiteTestFailed()
        }
      }

      if (ms > 0 && !page.isClosed()) {
        await page.waitForTimeout(ms)
      }
    },
    { auto: true },
  ],
})

export { expect }
