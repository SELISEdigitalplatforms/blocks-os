import { expect, type Locator, type Page, type Request, type Route } from "@playwright/test";
import { test } from "../../../support/test-base";
import {
  navigateToPeopleFlow,
  openRowMenuItemFlow,
  openInvitedPersonDetailsFlow,
} from "../../pages/project-settings/people";
import { capturePeopleSession } from "../../pages/project-settings/access-history";
import { openMenuFlow } from "../../pages/project-settings/project-access";
import {
  LONG_EMAIL,
  LONG_LAST_NAME,
  expectEverythingInsideDialog,
} from "../../pages/shared/readability";

/**
 * #656 (story #614, spec §10 T4 to T6) — the People search by email (#598), the answer to an
 * empty or blank project id (#599) and long names in the People dialogs (#640).
 *
 * Runs on dev after the merge with the suite's owner account on the project `test`. T4 and T5
 * read and search only. T6 puts two made-up people into the `People/Gets` answer with
 * `page.route` (nobody is created), opens each dialog and uses only Cancel: any write fails it.
 */

const ACTION_TIMEOUT = 30_000;
const PEOPLE_GETS = /\/api\/(os\/)?People\/Gets\/?$/i;
const SEARCH_PLACEHOLDER = "Minimum 3 characters…";
const VIEWPORTS = [
  { width: 360, height: 800 },
  { width: 1280, height: 900 },
];

type ApiHeaders = Record<string, string>;
type Answer = { status: number; json: Record<string, unknown> };

/** `GET ProjectAccess/<endpoint>` with the owner's session, from inside the page. */
async function projectAccessRequest(
  page: Page,
  headers: ApiHeaders,
  endpoint: "History" | "Features",
  query: string,
): Promise<Answer> {
  return page.evaluate(
    async ({ path, headers }) => {
      const response = await fetch(path, { method: "GET", headers, credentials: "include" });
      const text = await response.text();
      let json: Record<string, unknown> = {};
      try {
        json = text ? (JSON.parse(text) as Record<string, unknown>) : {};
      } catch {
        json = { raw: text };
      }
      return { status: response.status, json };
    },
    { path: `/api/os/ProjectAccess/${endpoint}${query}`, headers },
  );
}

const ownerRow = (page: Page): Locator =>
  page
    .getByRole("row")
    .filter({ has: page.getByText("Owner", { exact: true }) })
    .first();

async function searchByEmail(page: Page, text: string) {
  const field = page.getByRole("combobox").first();
  await field.click();
  await page.getByRole("option", { name: "Email", exact: true }).click();
  await page.getByPlaceholder(SEARCH_PLACEHOLDER).first().fill(text);
}

/** Made-up people of T6: one with a pending invitation, one active who may get a new activation mail. */
type PersonEntry = {
  peopleDetails: Record<string, unknown>;
  sharedEnviroments: Record<string, unknown>[];
  accessPolicies: string[];
  role: string;
};

const PENDING_ID = "e2e-640-pending";
const ACTIVE_ID = "e2e-640-active";
const PENDING_EMAIL = LONG_EMAIL;
const ACTIVE_EMAIL = LONG_EMAIL.replace("@", ".active@");
const ACTIVE_NAME = `Ada ${LONG_LAST_NAME}`;

function madeUpPeople(environment: Record<string, unknown>): PersonEntry[] {
  const person = (
    userId: string,
    email: string,
    firstName: string,
    lastName: string,
    confirmed: boolean,
  ): PersonEntry => ({
    peopleDetails: {
      userId,
      email,
      firstName,
      lastName,
      salutation: "",
      profileImageUrl: null,
      isActive: true,
      allowResendActivation: confirmed,
    },
    sharedEnviroments: [
      {
        ...environment,
        itemId: `${userId}-row`,
        isCreator: false,
        isInvitationSent: true,
        isInvitationConfirmed: confirmed,
        accessPolicies: [],
        featureGrants: null,
      },
    ],
    accessPolicies: [],
    role: "contributor",
  });
  return [
    person(PENDING_ID, PENDING_EMAIL, "", "", false),
    person(ACTIVE_ID, ACTIVE_EMAIL, "Ada", LONG_LAST_NAME, true),
  ];
}

/**
 * Adds the made-up people to the list answer, and answers a read of one of them (the person
 * page asks for one `userId`) with that person only. A failed fetch aborts: the page may be gone.
 */
async function stubPeople(page: Page) {
  await page.route(PEOPLE_GETS, async (route: Route) => {
    if (route.request().method() !== "POST") return route.fallback();
    let response: Awaited<ReturnType<Route["fetch"]>>;
    try {
      response = await route.fetch();
    } catch {
      await route.abort().catch(() => undefined);
      return;
    }
    const body = (await response.json()) as Record<string, unknown> & { peoples?: PersonEntry[] };
    const real = body.peoples ?? [];
    const owner = real.find((entry) => entry.sharedEnviroments.some((row) => row.isCreator));
    const environment = owner?.sharedEnviroments.find((row) => row.isCreator);
    if (!environment) {
      await route.fulfill({ response, json: body });
      return;
    }
    const made = madeUpPeople(environment);
    const asked = (route.request().postDataJSON() ?? {}) as { userId?: string };
    const one = made.find((entry) => entry.peopleDetails.userId === asked.userId);
    if (asked.userId && !one) {
      await route.fulfill({ response, json: body });
      return;
    }
    const peoples = one ? [one] : [...made, ...real];
    const count = (value: unknown) => (one ? 1 : Number(value ?? 0) + made.length);
    await route.fulfill({
      response,
      json: {
        ...body,
        peoples,
        totalCount: count(body.totalCount),
        peoplesTotalCount: count(body.peoplesTotalCount),
      },
    });
  });
}

/** A change to people or access: resend, remove, transfer, grant or save. Reads start with "Get". */
const isWrite = (request: Request) =>
  request.method() !== "GET" &&
  /\/api\/(os\/)?(People|ProjectAccess)\/(?!Get)/i.test(new URL(request.url()).pathname);

async function expectDialogFits(page: Page, dialog: Locator, text: string, what: string) {
  await expect(dialog).toBeVisible({ timeout: ACTION_TIMEOUT });
  await expect(dialog.getByText(text)).toBeVisible();
  await expectEverythingInsideDialog(dialog, what);
  await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(dialog).toBeHidden({ timeout: ACTION_TIMEOUT });
}

test.describe("small console fixes (#656)", () => {
  test.use({ actionTimeout: ACTION_TIMEOUT });

  test("T4: the owner is found by the whole email and by a part in upper case (#598 H6, H8)", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    await navigateToPeopleFlow(page);
    const row = ownerRow(page);
    await expect(row).toBeVisible({ timeout: ACTION_TIMEOUT });
    // The address is read from the list and compared, never printed.
    const email = ((await row.innerText()).match(/[^\s@]+@[^\s@]+\.[^\s@]+/) ?? [""])[0];
    expect(email.length > 0, "the owner's row shows an email").toBe(true);

    const local = email.split("@")[0];
    const part = (local.length >= 3 ? local : email.slice(0, 3)).toUpperCase();
    for (const [label, text] of [
      ["whole address", email],
      ["part in upper case", part],
    ]) {
      await test.step(`search by email: ${label}`, async () => {
        await searchByEmail(page, text);
        await expect(ownerRow(page)).toBeVisible({ timeout: ACTION_TIMEOUT });
        const shown = await ownerRow(page).innerText();
        expect(shown.includes(email), `the owner's row is shown for the ${label}`).toBe(true);
      });
    }
  });

  test("T5: empty and blank projectGroupId are answered like a missing one (#599 H9 to H11)", async ({
    page,
  }) => {
    test.setTimeout(180_000);
    const { headers, groupId } = await capturePeopleSession(page);
    for (const endpoint of ["History", "Features"] as const) {
      await test.step(`${endpoint}: missing, empty, blank, valid`, async () => {
        const missing = await projectAccessRequest(page, headers, endpoint, "");
        const empty = await projectAccessRequest(page, headers, endpoint, "?projectGroupId=");
        const blank = await projectAccessRequest(page, headers, endpoint, "?projectGroupId=%20");
        expect(missing.status).toBe(400);
        expect(missing.json.isSuccess).toBe(false);
        expect((missing.json.errors as Record<string, string>)?.property_missing).toBe(
          "ProjectGroupId is required.",
        );
        expect(empty, "empty id equals a missing id").toEqual(missing);
        expect(blank, "blank id equals a missing id").toEqual(missing);
        const valid = await projectAccessRequest(
          page,
          headers,
          endpoint,
          `?projectGroupId=${encodeURIComponent(groupId)}`,
        );
        expect(valid.status).toBe(200);
      });
    }
  });

  test("T6: long names and emails fit the People dialogs at 360 and 1280 px (#640 H13, H14)", async ({
    page,
  }) => {
    test.setTimeout(600_000);
    const writes: string[] = [];
    page.on("request", (request) => {
      if (isWrite(request)) writes.push(`${request.method()} ${new URL(request.url()).pathname}`);
    });
    try {
      await stubPeople(page);
      for (const viewport of VIEWPORTS) {
        const at = `${viewport.width} px`;
        await page.setViewportSize(viewport);

        await test.step(`list dialogs at ${at}`, async () => {
          await navigateToPeopleFlow(page);
          const pending = page.getByRole("row").filter({ hasText: PENDING_EMAIL });
          const active = page.getByRole("row").filter({ hasText: ACTIVE_EMAIL });
          await expect(pending).toBeVisible({ timeout: ACTION_TIMEOUT });
          await expect(active).toBeVisible({ timeout: ACTION_TIMEOUT });

          await (await openRowMenuItemFlow(page, pending, "Resend Invitation")).click();
          await expectDialogFits(
            page,
            page.getByRole("dialog").filter({ hasText: "Resend Invitation" }),
            PENDING_EMAIL,
            `resend invitation at ${at}`,
          );

          await (await openRowMenuItemFlow(page, active, "Resend Activation")).click();
          await expectDialogFits(
            page,
            page.getByRole("dialog").filter({ hasText: "Resend Activation" }),
            ACTIVE_EMAIL,
            `resend activation at ${at}`,
          );

          await (await openRowMenuItemFlow(page, active, "Transfer Ownership")).click();
          await expectDialogFits(
            page,
            page.getByRole("dialog").filter({ hasText: "Transfer Ownership" }),
            ACTIVE_EMAIL,
            `transfer ownership at ${at}`,
          );

          await (await openRowMenuItemFlow(page, active, "Remove access")).click();
          await expectDialogFits(
            page,
            page.getByRole("dialog").filter({ hasText: "Revoke" }),
            ACTIVE_NAME,
            `revoke access at ${at}`,
          );
        });

        await test.step(`person page dialogs at ${at}`, async () => {
          await openInvitedPersonDetailsFlow(
            page,
            page.getByRole("row").filter({ hasText: ACTIVE_EMAIL }),
          );
          const remove = page.getByRole("button", { name: /Remove access from/ }).first();
          await expect(remove).toBeVisible({ timeout: ACTION_TIMEOUT });
          await remove.click();
          await expectDialogFits(
            page,
            page.getByRole("dialog").filter({
              has: page.getByRole("heading", { name: "Remove Access", exact: true }),
            }),
            ACTIVE_EMAIL,
            `remove an environment at ${at}`,
          );

          await openMenuFlow(page, "Secret");
          const reveal = page.getByRole("checkbox", { name: /^Reveal value in / }).first();
          await reveal.check();
          await page.getByRole("button", { name: "Save changes" }).click();
          const box = page.getByRole("dialog").filter({ hasText: /sensitive access\?/ });
          await expectDialogFits(
            page,
            box,
            `Give ${ACTIVE_NAME} sensitive access?`,
            `give sensitive access at ${at}`,
          );
          // Back to the saved state, so that leaving the page asks nothing.
          await reveal.uncheck();
        });
      }
      expect(writes, "only Cancel was used: nothing is written").toEqual([]);
    } finally {
      await page.unrouteAll({ behavior: "ignoreErrors" });
      await page.setViewportSize({ width: 1440, height: 900 });
    }
  });
});
