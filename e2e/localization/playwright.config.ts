import { defineConfig, devices } from "@playwright/test";
import dotenv from "dotenv";
import fs from "fs";
import path from "path";

// Localization area suite (moved from the retired blocks-localization repository). It has its own config, like
// e2e/data, because its support code keeps its session and project fixtures in localization/fixtures and its
// suite setup and teardown are projects of their own. Run it from e2e/ with
// `npx playwright test -c localization/playwright.config.ts`, or `npm run test:localization`.
//
// A folder-local localization/.env.e2e wins over the shared e2e/.env.e2e (dotenv never overrides a variable
// that is already set, so the process environment wins over both).
dotenv.config({ path: path.resolve(__dirname, ".env.e2e") });
dotenv.config({ path: path.resolve(__dirname, "../.env.e2e") });

// The merged console (one host for every area), e.g. https://dev-os.blocksdevelopers.com.
const baseURL = process.env.E2E_BASE_URL;

if (!baseURL) {
  throw new Error(
    "E2E_BASE_URL is not set. Copy e2e/.env.e2e.example to e2e/.env.e2e and set E2E_BASE_URL to the console host.",
  );
}

const localizationSessionPath = path.resolve(__dirname, "fixtures/localization-session.json");
const localizationSessionState = fs.existsSync(localizationSessionPath)
  ? { storageState: localizationSessionPath }
  : {};

export default defineConfig({
  testDir: "./tests",
  fullyParallel: false,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 2 : 0,
  workers: 1,
  timeout: 120_000,
  reporter: [["html", { open: "never" }], ["list"]],
  globalSetup: "./global-setup.ts",
  use: {
    baseURL,
    trace: "on-first-retry",
    screenshot: "only-on-failure",
    video: "retain-on-failure",
    ignoreHTTPSErrors: true,
    launchOptions: {
      slowMo: process.env.E2E_SLOWMO ? Number(process.env.E2E_SLOWMO) : 0,
    },
  },
  // The suite never starts the app: it targets a running Api at E2E_BASE_URL (see e2e/README.md).
  projects: [
    {
      name: "setup",
      testMatch: /auth[\\/]login\.spec\.ts/,
      use: { ...devices["Desktop Chrome"] },
    },
    {
      name: "localization-setup",
      testMatch: /suite\.setup\.spec\.ts/,
      use: { ...devices["Desktop Chrome"] },
    },
    {
      name: "localization",
      testMatch: /.*\.spec\.ts/,
      testIgnore: [/auth[\\/]login\.spec\.ts/, /suite\.(setup|teardown)\.spec\.ts/],
      dependencies: ["localization-setup"],
      use: { ...devices["Desktop Chrome"], ...localizationSessionState },
    },
    {
      name: "localization-teardown",
      testMatch: /suite\.teardown\.spec\.ts/,
      dependencies: ["localization"],
      use: { ...devices["Desktop Chrome"], ...localizationSessionState },
    },
  ],
});
