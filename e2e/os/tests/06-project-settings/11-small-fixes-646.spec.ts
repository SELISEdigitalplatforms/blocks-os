import { expect, type Locator, type Page, type Request, type Route } from "@playwright/test";
import { test } from "../../../support/test-base";
import { navigateToPeopleFlow } from "../../pages/project-settings/people";
import { openAccessHistoryTabFlow } from "../../pages/project-settings/access-history";
import { isUsersListRequest, navigateToUsersFlow } from "../../pages/identity-and-access/users";

/**
 * os#660 (story #646, spec §10 T1 to T4) — an open People row menu stays open (#583), and a field
 * picked in a search box stays picked (#586).
 *
 * Runs on dev after the merge with the suite's owner account on the project `test`. T1 puts one
 * made-up invited person into the `People/Gets` answer with `page.route` (nobody is created) and
 * holds the feature list; it opens only a read. T2 to T4 only search. Nothing is written: T1
 * fails if a change to people or access is sent.
 */

const ACTION_TIMEOUT = 30_000;
const PEOPLE_GETS = /\/api\/(os\/)?People\/Gets\/?$/i;
const FEATURES = /\/api\/(os\/)?ProjectAccess\/Features/i;
const HISTORY = /\/api\/(os\/)?ProjectAccess\/History/i;
const SEARCH_PLACEHOLDER = "Minimum 3 characters…";
/** The People list and Access history send their search this long after the last key. */
const PEOPLE_DELAY_MS = 2_000;
/** IAM Users sends its search this long after the last key. */
const IAM_DELAY_MS = 300;
/** The owner's access summary on an environment chip of a People row. */
const ROW_ACCESS_SUMMARY = /^(\d+ menus?|Full|View only|Not set)$/;

const MADE_UP_ID = "e2e-583-invited";
const MADE_UP_EMAIL = "e2e.583.row.menu@example.com";

// ─── The search box (shared by People, Access history and IAM Users) ───

/** The visible search input; the toolbar also renders one for narrow screens. */
const searchInput = (page: Page): Locator =>
  page.getByPlaceholder(SEARCH_PLACEHOLDER).filter({ visible: true }).first();
/** The box around the input: field picker, input and clear button. */
const searchBox = (page: Page): Locator => searchInput(page).locator("xpath=..");
const fieldPicker = (page: Page): Locator => searchBox(page).getByRole("combobox");
const clearButton = (page: Page): Locator => searchBox(page).getByRole("button");

async function pickField(page: Page, field: "Name" | "Email") {
  await fieldPicker(page).click();
  await page.getByRole("option", { name: field, exact: true }).click();
  await expect(fieldPicker(page)).toContainText(field);
}

/** The owner's address, read from the People list and compared only, never printed. */
async function ownerEmail(page: Page): Promise<string> {
  const row = page
    .getByRole("row")
    .filter({ has: page.getByText("Owner", { exact: true }) })
    .first();
  await expect(row).toBeVisible({ timeout: ACTION_TIMEOUT });
  const email = ((await row.innerText()).match(/[^\s@]+@[^\s@]+\.[^\s@]+/) ?? [""])[0];
  expect(email.length > 0, "the owner's row shows an email").toBe(true);
  return email;
}

/**
 * Records the requests that match, from now until `stop()`: the finished ones by default (reopening
 * a page cancels its earlier requests), or every sent one with the time it was sent.
 */
function recordRequests(
  page: Page,
  matches: (request: Request) => boolean,
  event: "requestfinished" | "request" = "requestfinished",
) {
  const seen: Array<{ request: Request; at: number }> = [];
  const onRequest = (request: Request) => {
    if (matches(request)) seen.push({ request, at: Date.now() });
  };
  if (event === "request") page.on("request", onRequest);
  else page.on("requestfinished", onRequest);
  const stop = () =>
    event === "request" ? page.off("request", onRequest) : page.off("requestfinished", onRequest);
  return { seen, stop };
}

// ─── T1: a made-up invited person, so the owner has a row menu ───

type PersonEntry = {
  peopleDetails: Record<string, unknown>;
  sharedEnviroments: Array<Record<string, unknown>>;
  accessPolicies: string[];
  role: string;
};

/** Adds the made-up person to the list answer. A failed fetch aborts: the page may be gone. */
async function addMadeUpPerson(page: Page) {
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
    const asked = (route.request().postDataJSON() ?? {}) as { userId?: string; filter?: string };
    if (!environment || asked.userId || asked.filter) {
      await route.fulfill({ response, json: body });
      return;
    }
    const person: PersonEntry = {
      peopleDetails: {
        userId: MADE_UP_ID,
        email: MADE_UP_EMAIL,
        firstName: "",
        lastName: "",
        salutation: "",
        profileImageUrl: null,
        isActive: true,
        allowResendActivation: false,
      },
      sharedEnviroments: [
        {
          ...environment,
          itemId: `${MADE_UP_ID}-row`,
          isCreator: false,
          isInvitationSent: true,
          isInvitationConfirmed: false,
          accessPolicies: [],
          featureGrants: null,
        },
      ],
      accessPolicies: [],
      role: "contributor",
    };
    const count = (value: unknown) => Number(value ?? 0) + 1;
    await route.fulfill({
      response,
      json: {
        ...body,
        peoples: [person, ...real],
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

test.describe("small console fixes (#660)", () => {
  test.use({ actionTimeout: ACTION_TIMEOUT });

  test("T1: an open row menu stays open when the feature list arrives (#583 H15, H16)", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    const writes: string[] = [];
    page.on("request", (request) => {
      if (isWrite(request)) writes.push(`${request.method()} ${new URL(request.url()).pathname}`);
    });
    let release: () => void = () => undefined;
    const held = new Promise<void>((resolve) => (release = resolve));
    let featureReads = 0;
    try {
      await addMadeUpPerson(page);
      await page.route(FEATURES, async (route: Route) => {
        if (route.request().method() !== "GET") return route.fallback();
        featureReads += 1;
        await held;
        // A reload while the answer was held has already ended this request.
        await route.continue().catch(() => undefined);
      });

      await navigateToPeopleFlow(page);
      const row = page.getByRole("row").filter({ hasText: MADE_UP_EMAIL });
      await expect(row).toBeVisible({ timeout: ACTION_TIMEOUT });
      await expect.poll(() => featureReads, { timeout: ACTION_TIMEOUT }).toBeGreaterThan(0);
      await expect(row.getByText(ROW_ACCESS_SUMMARY)).toHaveCount(0);

      await row.getByRole("button", { name: "Open menu" }).click();
      const menu = page.getByRole("menu");
      await expect(menu).toBeVisible();
      // Marks this menu element: a menu made again would not carry the mark.
      await menu.evaluate((node) => node.setAttribute("data-e2e-583", "opened-before"));

      const answered = page.waitForResponse(
        (response) => FEATURES.test(response.url()) && response.request().method() === "GET",
      );
      release();
      expect((await answered).status()).toBe(200);

      await expect(row.getByText(ROW_ACCESS_SUMMARY).first()).toBeVisible({
        timeout: ACTION_TIMEOUT,
      });
      await expect(page.locator('[role="menu"][data-e2e-583="opened-before"]')).toBeVisible();

      await page.getByRole("menuitem", { name: "Access history", exact: true }).click();
      await expect(page).toHaveURL(/[?&]tab=history/);
      await expect(page).toHaveURL(new RegExp(`[?&]person=${MADE_UP_ID}(&|$)`));
      expect(writes, "nothing is written").toEqual([]);
    } finally {
      release();
      await page.unrouteAll({ behavior: "ignoreErrors" });
    }
  });

  test("T2: Access history keeps the picked field, and a cleared text stays cleared (#586 H18 to H20, C16)", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    await navigateToPeopleFlow(page);
    const email = await ownerEmail(page);
    await openAccessHistoryTabFlow(page);
    await pickField(page, "Name");
    const history = recordRequests(page, (request) => HISTORY.test(request.url()));
    const searches = () =>
      history.seen.map(({ request, at }) => {
        const params = new URL(request.url()).searchParams;
        return { search: params.get("search"), field: params.get("searchField"), at };
      });
    try {
      await test.step("type with Name picked, then pick Email within 2 seconds (H18, H19)", async () => {
        const started = Date.now();
        await searchInput(page).fill(email);
        await pickField(page, "Email");
        expect(Date.now() - started, "Email was picked within the delay").toBeLessThan(
          PEOPLE_DELAY_MS,
        );
        await page.waitForTimeout(PEOPLE_DELAY_MS + 1_000);
        await expect(fieldPicker(page)).toContainText("Email");
        const ofEmail = searches().filter((entry) => entry.search === email);
        expect(ofEmail.filter((entry) => entry.field === "email")).toHaveLength(1);
        expect(
          ofEmail.filter((entry) => entry.field !== "email"),
          "nobody is searched by name",
        ).toHaveLength(0);
      });

      await test.step("type more letters, then clear within 2 seconds (H20)", async () => {
        const longer = `${email}zz`;
        await searchInput(page).fill(longer);
        await clearButton(page).click();
        await page.waitForTimeout(PEOPLE_DELAY_MS + 1_000);
        await expect(searchInput(page)).toHaveValue("");
        expect(searches().filter((entry) => entry.search === longer)).toHaveLength(0);
        await expect(page).not.toHaveURL(/historySearch=/);
      });

      await test.step("type without changing the field: searched after the delay (C16)", async () => {
        const part = email.split("@")[0].slice(0, 3).padEnd(3, "a");
        const typed = Date.now();
        await searchInput(page).fill(part);
        await expect
          .poll(() => searches().filter((e) => e.search === part && e.field === "email").length, {
            timeout: ACTION_TIMEOUT,
          })
          .toBe(1);
        const sent = searches().find((e) => e.search === part)!;
        expect(sent.at - typed, "the search waits for the delay").toBeGreaterThanOrEqual(
          PEOPLE_DELAY_MS - 500,
        );
      });
    } finally {
      history.stop();
    }
  });

  test("T3: the People list keeps the picked field when the result is already known (#586 H18, H19)", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    await navigateToPeopleFlow(page);
    const email = await ownerEmail(page);
    const ownerRow = page.getByRole("row").filter({ hasText: email });

    await pickField(page, "Email");
    await searchInput(page).fill(email);
    await expect(ownerRow).toBeVisible({ timeout: ACTION_TIMEOUT });
    await expect(page).toHaveURL(/[?&]search=/, { timeout: ACTION_TIMEOUT });
    await clearButton(page).click();
    await pickField(page, "Name");

    const people = recordRequests(
      page,
      (request) => PEOPLE_GETS.test(request.url()) && request.method() === "POST",
    );
    try {
      const started = Date.now();
      await searchInput(page).fill(email);
      await pickField(page, "Email");
      expect(Date.now() - started, "Email was picked within the delay").toBeLessThan(
        PEOPLE_DELAY_MS,
      );
      await page.waitForTimeout(PEOPLE_DELAY_MS + 1_000);

      await expect(fieldPicker(page)).toContainText("Email");
      await expect(searchInput(page)).toHaveValue(email);
      await expect(ownerRow).toBeVisible({ timeout: ACTION_TIMEOUT });
      const byName = people.seen.filter(({ request }) => {
        const body = (request.postDataJSON() ?? {}) as { filter?: string; searchField?: string };
        return body.filter === email && body.searchField === "name";
      });
      expect(byName, "no People/Gets request searches the address by name").toHaveLength(0);
    } finally {
      people.stop();
    }
  });

  test("T4: IAM Users keeps the picked field and the cleared text (#586 H21)", async ({ page }) => {
    test.setTimeout(300_000);
    await navigateToUsersFlow(page);
    const text = `e2e586${Date.now().toString(36)}`;
    const mail = fieldPicker(page).locator("svg.lucide-mail");

    // The field must be picked within 0.3 seconds of the last key. When the runner is slower, the
    // first search has already run and the attempt proves nothing, so it is tried again.
    let proved = false;
    for (let attempt = 1; attempt <= 3 && !proved; attempt += 1) {
      await test.step(`attempt ${attempt}`, async () => {
        const wasEmail = (await mail.count()) > 0;
        const searched = recordRequests(
          page,
          (request) => isUsersListRequest(request) && (request.postData() ?? "").includes(text),
          "request",
        );
        try {
          const started = Date.now();
          await searchInput(page).fill(text);
          await fieldPicker(page).click();
          // The options show icons only: Email first, then Name.
          await page
            .getByRole("option")
            .nth(wasEmail ? 1 : 0)
            .click();
          const picked = Date.now();
          await page.waitForTimeout(IAM_DELAY_MS + 700);

          const tooSlow =
            picked - started >= IAM_DELAY_MS || searched.seen.some(({ at }) => at <= picked);
          if (tooSlow) return;
          await expect(mail).toHaveCount(wasEmail ? 0 : 1);
          await expect(searchInput(page)).toHaveValue("");
          expect(searched.seen, "no request searches the text").toHaveLength(0);
          proved = true;
        } finally {
          searched.stop();
        }
      });
    }
    expect(proved, "the field was picked within 0.3 seconds in one of three attempts").toBe(true);
  });
});
