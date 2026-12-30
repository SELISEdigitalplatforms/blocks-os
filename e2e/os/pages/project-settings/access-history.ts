import { expect, type Locator, type Page, type Request } from "@playwright/test";
import { navigateToPeopleFlow, openRowMenuItemFlow } from "./people";

/**
 * Page object of the owner's "Access history" tab, the confirmation box of the access page and
 * the history endpoint (SPEC38 §10). Next to project-access.ts.
 */

const HISTORY_PATH = /\/api\/(os\/)?ProjectAccess\/History/i;
const SAVE_PATH = /\/ProjectAccess\/Save/i;
/** The tab's search box sends its search this long after the last key (`debounceMs`). */
const SEARCH_DELAY_MS = 2_000;

export async function openAccessHistoryTabFlow(page: Page) {
  const tab = page.getByRole("tab", { name: "Access history" });
  await expect(tab).toBeVisible({ timeout: 30_000 });
  const answered = page.waitForResponse((response) => HISTORY_PATH.test(response.url()));
  await tab.click();
  expect((await answered).status()).toBe(200);
  await expect(page).toHaveURL(/[?&]tab=history/);
}

/** The newest entry of one person, in the table of a wide screen. */
export const newestEntryOf = (page: Page, text: string): Locator =>
  page.getByRole("table").getByRole("row").filter({ hasText: text }).first();

/**
 * Opens the history of one person from their row menu on the People list (H8).
 *
 * Post-merge run r3 opened the menu on the freshly loaded filtered list before the feature list
 * arrived; the rebuilt action cell removed the open menu and the click waited until the test
 * timeout. `openRowMenuItemFlow` waits for the row's access summary and reopens the menu.
 */
export async function openPersonHistoryFromRowMenuFlow(page: Page, email: string) {
  await page.getByRole("tab", { name: "People" }).click();
  const row = page.getByRole("row").filter({ hasText: email });
  const item = await openRowMenuItemFlow(page, row, "Access history");
  const answered = page.waitForResponse((response) => HISTORY_PATH.test(response.url()));
  await item.click();
  expect((await answered).status()).toBe(200);
  await expect(page).toHaveURL(/[?&]person=/);
}

export async function showEveryoneFlow(page: Page) {
  const answered = page.waitForResponse(
    (response) => HISTORY_PATH.test(response.url()) && !/[?&]userId=/.test(response.url()),
  );
  await page.getByRole("button", { name: "Show everyone" }).click();
  await answered;
}

/**
 * Picks one value of a filter of the tab (Environment or Change) and waits for the History answer
 * that uses it (`answeredWith` checks its address).
 *
 * The trigger is found by its exact name: post-merge run r4 clicked the header's "Change theme"
 * button with a prefix match. So call this while the filter has nothing picked yet (a picked value
 * adds a count to the name). The table keeps the previous rows until the answer arrives
 * (`keepPreviousData`), so a check of the rows must wait for that answer first.
 */
export async function pickFilterFlow(
  page: Page,
  filter: "Environment" | "Change",
  value: string,
  answeredWith: (url: URL) => boolean,
) {
  await page.getByRole("button", { name: filter, exact: true }).click();
  const answered = page.waitForResponse(
    (response) => HISTORY_PATH.test(response.url()) && answeredWith(new URL(response.url())),
  );
  await page.getByRole("option", { name: value, exact: true }).click();
  expect((await answered).status()).toBe(200);
  await page.keyboard.press("Escape");
}

/**
 * Searches the tab: picks the field first, then types. The other order depends on timing: the box
 * sends its search 2 s after the last key, and a field picked within those 2 s is set back by the
 * delayed call (story #586). A text of 3 characters or more waits for the History answer that
 * searches it in that field; a shorter one sends no search.
 */
export async function searchHistoryFlow(page: Page, field: "Name" | "Email", text: string) {
  await page
    .getByRole("combobox")
    .filter({ hasText: /Name|Email/ })
    .first()
    .click();
  await page.getByRole("option", { name: field, exact: true }).click();
  const search = page.getByPlaceholder("Minimum 3 characters…").first();
  if (text.trim().length < 3) {
    // Nothing may be searched: wait until the delayed call has run, then check that no History
    // request carried a search. This also lets that call finish before another field is picked.
    const searched: string[] = [];
    const onRequest = (request: Request) => {
      if (HISTORY_PATH.test(request.url()) && new URL(request.url()).searchParams.has("search")) {
        searched.push(request.url());
      }
    };
    page.on("request", onRequest);
    try {
      await search.fill(text);
      await page.waitForTimeout(SEARCH_DELAY_MS + 500);
    } finally {
      page.off("request", onRequest);
    }
    expect(searched, "no History request searches a text shorter than 3 characters").toHaveLength(
      0,
    );
    return;
  }
  const answered = page.waitForResponse((response) => {
    if (!HISTORY_PATH.test(response.url())) return false;
    const params = new URL(response.url()).searchParams;
    return params.get("search") === text && params.get("searchField") === field.toLowerCase();
  });
  await search.fill(text);
  expect((await answered).status()).toBe(200);
}

export async function resetHistoryFiltersFlow(page: Page) {
  await page.getByRole("button", { name: "Reset" }).first().click();
  await expect(page).not.toHaveURL(/historyChanges=|historySearch=/);
}

/** Clicks "Save changes" on the access page, expecting the confirmation box instead of a request. */
export async function openConfirmationBoxFlow(page: Page): Promise<Locator> {
  const saves: string[] = [];
  const onRequest = (request: Request) => {
    if (SAVE_PATH.test(request.url()) && request.method() === "POST") saves.push(request.url());
  };
  page.on("request", onRequest);
  try {
    await page.getByRole("button", { name: "Save changes" }).click();
    const box = page.getByRole("dialog");
    await expect(box.getByText(/^Give .+ sensitive access\?$/)).toBeVisible({ timeout: 15_000 });
    expect(saves).toHaveLength(0);
    return box;
  } finally {
    page.off("request", onRequest);
  }
}

/** Cancel in the box sends nothing (C13). */
export async function cancelConfirmationBoxFlow(page: Page, box: Locator) {
  const saves: string[] = [];
  const onRequest = (request: Request) => {
    if (SAVE_PATH.test(request.url()) && request.method() === "POST") saves.push(request.url());
  };
  page.on("request", onRequest);
  try {
    await box.getByRole("button", { name: "Cancel" }).click();
    await expect(box).toBeHidden();
    expect(saves).toHaveLength(0);
  } finally {
    page.off("request", onRequest);
  }
}

/** "Save changes" in the box: exactly one Save request, answered 200 (H10, C14). */
export async function confirmInBoxFlow(page: Page, box: Locator) {
  const saves: string[] = [];
  const onRequest = (request: Request) => {
    if (SAVE_PATH.test(request.url()) && request.method() === "POST") saves.push(request.url());
  };
  page.on("request", onRequest);
  try {
    const saved = page.waitForResponse(
      (response) => SAVE_PATH.test(response.url()) && response.request().method() === "POST",
    );
    await box.getByRole("button", { name: "Save changes" }).click();
    expect((await saved).status()).toBe(200);
    await expect(box).toBeHidden({ timeout: 15_000 });
    await expect(page.getByText("Saved. Takes effect within 30 seconds.")).toBeVisible({
      timeout: 15_000,
    });
    expect(saves).toHaveLength(1);
  } finally {
    page.off("request", onRequest);
  }
}

type ApiHeaders = Record<string, string>;

/** The console's own People/Gets call: its headers and the project group it asks for. */
export async function capturePeopleSession(
  page: Page,
): Promise<{ headers: ApiHeaders; groupId: string }> {
  let captured: { headers: ApiHeaders; groupId: string } | null = null;
  const onRequest = (request: Request) => {
    if (!/\/api\/(os\/)?People\/Gets\/?$/i.test(request.url()) || request.method() !== "POST") {
      return;
    }
    const body = (request.postDataJSON() ?? {}) as { projectGroupId?: string };
    if (!body.projectGroupId) return;
    const source = request.headers();
    const headers: ApiHeaders = {};
    for (const key of ["authorization", "x-blocks-key", "x-requested-with"]) {
      if (source[key]) headers[key] = source[key];
    }
    captured = { headers, groupId: body.projectGroupId };
  };
  page.on("request", onRequest);
  try {
    await navigateToPeopleFlow(page);
    await expect.poll(() => captured !== null, { timeout: 30_000 }).toBe(true);
  } finally {
    page.off("request", onRequest);
  }
  return captured!;
}

/** `GET ProjectAccess/History` with the owner's session, from inside the page. */
export async function historyRequest(
  page: Page,
  headers: ApiHeaders,
  query: string,
): Promise<{ status: number; json: Record<string, unknown> }> {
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
    { path: `/api/os/ProjectAccess/History${query}`, headers },
  );
}
