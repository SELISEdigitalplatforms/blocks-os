import type { Page, Request, Route } from "@playwright/test";
import { test, expect } from "../../../support/test-base";
import { e2eBaseUrl } from "../../../support/env";
import { switchUserTabFlow } from "../../pages/identity-and-access/users";
import {
  IamTraffic,
  SCREENSHOT_THEMES,
  SCREENSHOT_VIEWPORTS,
  applyTheme,
  assertDummyTarget,
  attachScreenshot,
  findOrInviteDummyUser,
  notifications,
  openUserDetail,
  reloadUserDetail,
  u2Email,
  type DummyUser,
  type LoadedUser,
} from "../../pages/identity-and-access/user-status";
import {
  LONG_EMAIL,
  LONG_LAST_NAME,
  expectEverythingInsideDialog,
  expectReadable,
} from "../../pages/shared/readability";

// os#591 (story os#589) — "Sign out all sessions" on a person's Sessions tab (spec §10.2).
//
// The person is the dummy invitee U2 of the #760 spec (never signed in, so it has no sessions).
// Sessions and the failing answers are stubbed with page.route; the last confirmation goes to
// blocks-iam for real and must end nothing (0 and 0). No real account is changed.

const DESKTOP = { width: 1440, height: 900 };
const ACTION_TIMEOUT = 30_000;
const BUTTON = "Sign out all sessions";
const TEXT = {
  dialogTitle: "Sign out all sessions?",
  hint: "Required. Saved in the audit record and sent to this person in a notification.",
  tooShort: "Enter a reason of at least 3 characters.",
  forbidden: "You don't have permission to sign out all sessions of this person.",
  partial: "2 ended, 1 could not be ended. Try again.",
  zeroEnded: "0 sessions ended.",
  noSessions: "No sessions",
};
const REASON = "E2E sign out all sessions (#589)";

const isSessionsRead = (request: Request, userId: string) => {
  if (request.method() !== "GET") return false;
  const url = new URL(request.url());
  return url.pathname.endsWith("/api/security/sessions") && url.searchParams.get("uid") === userId;
};

const isRevokeAll = (request: Request, userId: string) =>
  request.method() === "POST" &&
  new URL(request.url()).pathname.endsWith(`/api/security/users/${userId}/sessions/revoke`);

function corsHeaders(route: Route): Record<string, string> {
  const origin = route.request().headers()["origin"] ?? new URL(e2eBaseUrl()).origin;
  return {
    "access-control-allow-origin": origin,
    "access-control-allow-credentials": "true",
  };
}

function oneSession(userId: string) {
  const now = new Date();
  const inHours = (h: number) => new Date(now.getTime() + h * 3_600_000).toISOString();
  return [
    {
      sessionId: "e2e-589-session-1",
      tenantId: "e2e",
      userId,
      createdAt: now.toISOString(),
      lastActivityAt: now.toISOString(),
      absoluteExpiry: inHours(24),
      idleExpiry: inHours(1),
      isCurrent: false,
      status: "Active",
      primaryDeviceName: "E2E laptop",
      primaryOperatingSystem: "Linux",
      primaryBrowser: "Chrome",
      primaryIpAddress: "192.0.2.10",
      applicationCount: 1,
      clientIds: ["e2e-client"],
    },
  ];
}

async function stubSessions(page: Page, userId: string) {
  await page.route(
    (url) => url.pathname.endsWith("/api/security/sessions"),
    (route) =>
      isSessionsRead(route.request(), userId)
        ? route.fulfill({ status: 200, json: oneSession(userId), headers: corsHeaders(route) })
        : route.fallback(),
  );
}

async function stubRevokeAll(page: Page, userId: string, answer: (route: Route) => Promise<void>) {
  await page.route(
    (url) => url.pathname.endsWith(`/api/security/users/${userId}/sessions/revoke`),
    (route) => (route.request().method() === "POST" ? answer(route) : route.fallback()),
  );
}

const signOutAllButton = (page: Page) =>
  page.getByRole("button", { name: BUTTON, exact: true }).filter({ visible: true });

const signOutAllDialog = (page: Page) =>
  page.getByRole("dialog").filter({ has: page.getByRole("heading", { name: TEXT.dialogTitle }) });

const reasonField = (page: Page) => signOutAllDialog(page).getByRole("textbox", { name: "Reason" });

const confirmButton = (page: Page) =>
  signOutAllDialog(page).getByRole("button", { name: BUTTON, exact: true });

const requestError = (page: Page) => signOutAllDialog(page).getByRole("alert");

/** Below 768 px the profile shows its tabs as a select instead of a tab list. */
async function openSessionsTab(page: Page) {
  const width = page.viewportSize()?.width ?? DESKTOP.width;
  if (width >= 768) {
    await switchUserTabFlow(page, "Sessions");
  } else {
    const select = page.getByRole("combobox").filter({ visible: true }).first();
    await select.click();
    await page.getByRole("option", { name: "Sessions", exact: true }).click();
    await expect(select).toHaveText(/Sessions/);
  }
  await expect(signOutAllButton(page)).toBeVisible({ timeout: ACTION_TIMEOUT });
}

/**
 * Replaces the name and email of U2's user-by-id answer (os#640 T3). The real answer is fetched
 * first; a failed fetch aborts, because the page may be gone (as `simulateMemberAccess` does).
 * A later call's handler runs first, so each case replaces the previous one.
 */
async function stubPersonName(
  page: Page,
  userId: string,
  person: { firstName: string; lastName: string; email?: string },
) {
  await page.route(
    (url) => url.pathname.endsWith(`/api/iam/users/${userId}`),
    async (route) => {
      if (route.request().method() !== "GET") return route.fallback();
      let response: Awaited<ReturnType<Route["fetch"]>>;
      try {
        response = await route.fetch();
      } catch {
        await route.abort().catch(() => undefined);
        return;
      }
      const body = (await response.json()) as Record<string, unknown> & {
        data?: Record<string, unknown>;
      };
      const replace = (user: Record<string, unknown>) => ({ ...user, ...person });
      const json = body.data ? { ...body, data: replace(body.data) } : replace(body);
      await route.fulfill({ response, json });
    },
  );
}

async function openDialog(page: Page) {
  await signOutAllButton(page).click();
  await expect(signOutAllDialog(page)).toBeVisible({ timeout: ACTION_TIMEOUT });
}

test.describe("#589 sign out all sessions of a person", () => {
  test.use({ viewport: DESKTOP, actionTimeout: ACTION_TIMEOUT });

  test("#589 H1-H10 C4 C5 C7 C8 C9 C11: button, dialog, results and screenshots on U2", async ({
    page,
  }, testInfo) => {
    test.setTimeout(600_000);
    let loaded: LoadedUser | null = null;
    const revokePosts: Request[] = [];
    const sessionReads: Request[] = [];
    // Before each confirmation: the page shows U2, never the logged-in account.
    const assertTarget = () => {
      expect(loaded, "U2's detail page must be loaded").not.toBeNull();
      assertDummyTarget(loaded as LoadedUser, u2Email());
    };

    try {
      const person: DummyUser = await test.step("setup: dummy invitee U2", () =>
        findOrInviteDummyUser(page, u2Email()));
      const traffic = new IamTraffic(page);
      page.on("request", (request) => {
        if (isRevokeAll(request, person.id)) revokePosts.push(request);
      });
      // Count finished reads only: opening the detail page again cancels the previous page's read
      // (net::ERR_ABORTED), which is not a request the tab sends.
      page.on("requestfinished", (request) => {
        if (isSessionsRead(request, person.id)) sessionReads.push(request);
      });

      await test.step("1: no sessions, button disabled, one sessions GET (C4, C11)", async () => {
        sessionReads.length = 0;
        loaded = await openUserDetail(page, person.id);
        assertDummyTarget(loaded, person.email);
        await openSessionsTab(page);
        await expect(page.getByText(TEXT.noSessions, { exact: true })).toBeVisible({
          timeout: ACTION_TIMEOUT,
        });
        await expect(signOutAllButton(page)).toBeDisabled();
        await traffic.waitForQuiet();
        expect(sessionReads, "one sessions request for the person").toHaveLength(1);
      });

      await test.step("2: one stubbed session, row Sign out and the button enabled (H1, C9)", async () => {
        await stubSessions(page, person.id);
        loaded = await reloadUserDetail(page, person.id);
        assertDummyTarget(loaded, person.email);
        await openSessionsTab(page);
        await expect(page.getByText("E2E laptop", { exact: true })).toBeVisible({
          timeout: ACTION_TIMEOUT,
        });
        await expect(
          page.getByRole("button", { name: "Sign out", exact: true }).first(),
        ).toBeVisible();
        await expect(signOutAllButton(page)).toBeEnabled();
      });

      await test.step("3: too short, cancel, focus back, empty on reopen (H2, H3, H8, H9, C5)", async () => {
        await openDialog(page);
        await expect(signOutAllDialog(page).getByText(TEXT.hint, { exact: true })).toBeVisible();
        await expect(reasonField(page)).toHaveValue("");
        await reasonField(page).fill("ab");
        await confirmButton(page).click();
        await expect(
          signOutAllDialog(page).getByText(TEXT.tooShort, { exact: true }),
        ).toBeVisible();
        await signOutAllDialog(page).getByRole("button", { name: "Cancel", exact: true }).click();
        await expect(signOutAllDialog(page)).toBeHidden({ timeout: ACTION_TIMEOUT });
        await expect(signOutAllButton(page)).toBeFocused();
        expect(revokePosts, "nothing is sent for a short reason or a cancel").toHaveLength(0);
        await openDialog(page);
        await expect(reasonField(page)).toHaveValue("");
        await expect(signOutAllDialog(page).getByText(TEXT.tooShort, { exact: true })).toBeHidden();
      });

      await test.step("4: a 403 with an empty body keeps the dialog and the reason (C8)", async () => {
        await stubRevokeAll(page, person.id, (route) =>
          route.fulfill({ status: 403, body: "", headers: corsHeaders(route) }),
        );
        assertTarget();
        await reasonField(page).fill(REASON);
        await confirmButton(page).click();
        await expect(requestError(page)).toHaveText(TEXT.forbidden, { timeout: ACTION_TIMEOUT });
        await expect(reasonField(page)).toHaveValue(REASON);
        await expect(signOutAllDialog(page)).toBeVisible();
      });

      await test.step("5: 2 ended and 1 failed keeps the dialog with both numbers (C7)", async () => {
        await page.unrouteAll({ behavior: "ignoreErrors" });
        await stubSessions(page, person.id);
        await stubRevokeAll(page, person.id, (route) =>
          route.fulfill({
            status: 200,
            json: { revokedSessions: 2, failedSessions: 1 },
            headers: corsHeaders(route),
          }),
        );
        assertTarget();
        await confirmButton(page).click();
        await expect(requestError(page)).toHaveText(TEXT.partial, { timeout: ACTION_TIMEOUT });
        await expect(reasonField(page)).toHaveValue(REASON);
      });

      await test.step("6: the real answer for a person without sessions is 0 and 0 (H4, H6, C11)", async () => {
        await page.unrouteAll({ behavior: "ignoreErrors" });
        await stubSessions(page, person.id);
        revokePosts.length = 0;
        await reasonField(page).fill(`  ${REASON}  `);
        assertTarget();
        const answer = page.waitForResponse(
          (response) => isRevokeAll(response.request(), person.id),
          {
            timeout: ACTION_TIMEOUT,
          },
        );
        await confirmButton(page).click();
        const response = await answer;
        expect(response.status()).toBe(200);
        expect(await response.json()).toEqual({ revokedSessions: 0, failedSessions: 0 });
        expect(response.request().postDataJSON()).toEqual({ reason: REASON });
        await expect(notifications(page).getByText(TEXT.zeroEnded, { exact: true })).toBeVisible({
          timeout: ACTION_TIMEOUT,
        });
        await expect(signOutAllDialog(page)).toBeHidden({ timeout: ACTION_TIMEOUT });
        expect(revokePosts, "one POST per confirmation").toHaveLength(1);
      });

      await test.step("7: screenshots of the list and of the dialog with an error (H10)", async () => {
        await stubRevokeAll(page, person.id, (route) =>
          route.fulfill({ status: 403, body: "", headers: corsHeaders(route) }),
        );
        for (const theme of SCREENSHOT_THEMES) {
          for (const viewport of SCREENSHOT_VIEWPORTS) {
            await page.setViewportSize({ width: viewport.width, height: viewport.height });
            loaded = await reloadUserDetail(page, person.id);
            assertDummyTarget(loaded, person.email);
            await applyTheme(page, theme);
            await openSessionsTab(page);
            await expect(signOutAllButton(page)).toBeEnabled({ timeout: ACTION_TIMEOUT });
            await attachScreenshot(page, testInfo, `589-list-${theme}-${viewport.name}`);

            await openDialog(page);
            await reasonField(page).fill(REASON);
            await confirmButton(page).click();
            await expect(requestError(page)).toHaveText(TEXT.forbidden, {
              timeout: ACTION_TIMEOUT,
            });
            const overflow = await signOutAllDialog(page).evaluate(
              (el) => el.scrollWidth - el.clientWidth,
            );
            expect(overflow, "the dialog has no horizontal scroll").toBeLessThanOrEqual(0);
            await attachScreenshot(page, testInfo, `589-dialog-error-${theme}-${viewport.name}`);
            await signOutAllDialog(page)
              .getByRole("button", { name: "Cancel", exact: true })
              .click();
            await expect(signOutAllDialog(page)).toBeHidden({ timeout: ACTION_TIMEOUT });
          }
        }
      });
    } finally {
      await page.unrouteAll({ behavior: "ignoreErrors" });
      await page.setViewportSize(DESKTOP);
      await applyTheme(page, "light").catch(() => undefined);
    }
  });
  test("#614 #640 T2 T3: readable error in the dark theme, long names inside the dialog", async ({
    page,
  }) => {
    test.setTimeout(420_000);
    const writes: Request[] = [];
    try {
      const person: DummyUser = await test.step("setup: dummy invitee U2", () =>
        findOrInviteDummyUser(page, u2Email()));
      page.on("request", (request) => {
        if (isRevokeAll(request, person.id)) writes.push(request);
      });
      await stubSessions(page, person.id);
      const loaded = await openUserDetail(page, person.id);
      assertDummyTarget(loaded, person.email);

      await test.step("T2: a reason of 2 letters shows a readable error in the dark theme (H1)", async () => {
        await applyTheme(page, "dark");
        await openSessionsTab(page);
        await openDialog(page);
        await reasonField(page).fill("ab");
        await confirmButton(page).click();
        await expectReadable(
          signOutAllDialog(page).getByText(TEXT.tooShort, { exact: true }),
          "reason error, dark theme",
        );
        await signOutAllDialog(page).getByRole("button", { name: "Cancel", exact: true }).click();
        await expect(signOutAllDialog(page)).toBeHidden({ timeout: ACTION_TIMEOUT });
        await applyTheme(page, "light");
        expect(writes, "nothing is sent").toHaveLength(0);
      });

      const cases = [
        {
          label: "a 61 letter last name",
          person: { firstName: "Ada", lastName: LONG_LAST_NAME },
          shown: `Ada ${LONG_LAST_NAME}`,
        },
        {
          label: "no name and a 55 character email name",
          person: { firstName: "", lastName: "", email: LONG_EMAIL },
          shown: LONG_EMAIL.split("@")[0],
        },
      ];
      for (const viewport of [
        { width: 360, height: 800 },
        { width: 1280, height: 900 },
      ]) {
        for (const item of cases) {
          await test.step(`T3: ${item.label} at ${viewport.width} px fits the dialog (H12, H14)`, async () => {
            await page.setViewportSize(viewport);
            await stubPersonName(page, person.id, item.person);
            await reloadUserDetail(page, person.id);
            await openSessionsTab(page);
            await openDialog(page);
            const dialog = signOutAllDialog(page);
            await expect(
              dialog.getByText(`This ends all sessions of ${item.shown}.`, { exact: true }),
            ).toBeVisible();
            await expect(dialog.getByText(TEXT.hint, { exact: true })).toBeVisible();
            await expect(reasonField(page)).toBeVisible();
            await expectEverythingInsideDialog(dialog, `${item.label} at ${viewport.width} px`);
            await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
            await expect(dialog).toBeHidden({ timeout: ACTION_TIMEOUT });
          });
        }
      }
      expect(writes, "only Cancel was used: nothing is sent").toHaveLength(0);
    } finally {
      await page.unrouteAll({ behavior: "ignoreErrors" });
      await page.setViewportSize(DESKTOP);
      await applyTheme(page, "light").catch(() => undefined);
    }
  });
});
