import { defineConfig, devices } from "@playwright/test";

/**
 * The two-replica suite against deploy/compose.replicas.yml (see e2e/README.md, "Two-replica suite"). It needs no IAM
 * and no credentials: global-setup makes a signing certificate for the compose tenant and the tests mint their own
 * tokens. Serial: the concurrency checks read the whole stack's logs and data.
 */
export default defineConfig({
  testDir: "./replicas",
  fullyParallel: false,
  workers: 1,
  timeout: 300_000,
  reporter: [["list"], ["json", { outputFile: "test-results/replicas.json" }]],
  globalSetup: "./replicas/global-setup.ts",
  use: {
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
  },
  projects: [
    { name: "api", testMatch: /api\.spec\.ts/ },
    { name: "concurrency", testMatch: /concurrency\.spec\.ts/ },
    { name: "limits", testMatch: /limits\.spec\.ts/ },
    {
      name: "console",
      testMatch: /console\.spec\.ts/,
      use: {
        ...devices["Desktop Chrome"],
        // A Chromium already on the machine, when it is not the build this Playwright version pins.
        launchOptions: process.env.REPLICAS_CHROMIUM_PATH
          ? { executablePath: process.env.REPLICAS_CHROMIUM_PATH }
          : {},
      },
    },
  ],
});
