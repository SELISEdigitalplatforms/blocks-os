import { test, expect } from "../../support/test-base";
import { e2eCredentials } from "../../support/env";
import { loginThroughOidc } from "../../support/login-helper";

test.describe("Authentication", () => {
  test.beforeAll(() => {
    e2eCredentials();
  });

  test("logs in through dev-iam and lands on the console", async ({ page }) => {
    const holdMs = Number(process.env.E2E_HOLD_MS ?? 0);
    if (holdMs > 0) test.setTimeout(holdMs + 120_000);

    await loginThroughOidc(page);

    await expect(
      page.getByRole("heading", {
        name: /Your Blocks Projects|Welcome to SELISE Blocks/,
      }),
    ).toBeVisible({ timeout: 20_000 });

    // Save the authenticated session once for all downstream e2e projects.
    await page.context().storageState({ path: "fixtures/auth.json" });

    await page.getByRole("button", { name: "Open user menu" }).click();
    await page.getByText("Log out").click();
    // Drift 6e387ec2 (PR #3, data runs from blocks-os-net-react; cut-over 3ca016a8 / PR #30): the logged-out
    // landing page is the unified console's own, headed "blocks OS" (as in e2e/os auth/login.spec.ts).
    await expect(page.getByRole("heading", { name: "blocks OS" })).toBeVisible({
      timeout: 30_000,
    });

    if (holdMs > 0) {
      await page.waitForTimeout(holdMs);
    }
  });
});
