import {
  expect,
  test,
  type Locator,
  type Page,
  type Request,
  type Response,
  type TestInfo,
} from "@playwright/test";
import { openEmailManagement } from "../../../support/os-helpers";
import { callMailApi, type MailApi } from "./mail-template-subject";

/**
 * #377 (story #373) §10: a test mail through an SMTP configuration that cannot deliver answers
 * with a safe failure code. The configuration and template are made by the test and deleted at
 * the end; the code itself depends on dev's DNS and egress, so any safe code passes.
 */

/** The response shape of a failed send (§6.4). */
export type SendFailure = {
  status: number;
  errors: { Send?: string; Code?: string } & Record<string, unknown>;
  raw: string;
};

/** A safe code: upper-case letters, digits and underscores only. */
export const SAFE_CODE = /^[A-Z0-9_]+$/;

const MAIL_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

// The console sends the test mail to the logic area on the os host (/api/logic/Mail/SendToAny,
// client endpoint.constant.ts); the os and bare paths are accepted too.
const SEND_TO_ANY_URL = /\/api\/(?:logic\/|os\/)?Mail\/SendToAny\/?(\?.*)?$/i;

/**
 * Whether `send` is exactly `The mail was not sent (<code>). Mail id: <uuid>` (H1). Compared as
 * text, with only the mail id matched by a fixed pattern.
 */
export function isSendSentence(send: string, code: string): boolean {
  const prefix = `The mail was not sent (${code}). Mail id: `;
  return send.startsWith(prefix) && MAIL_ID.test(send.slice(prefix.length));
}

/** The names the test gives its configuration and template, and the template's subject. */
export function failureFixtureNames(stamp = Date.now()) {
  return {
    config: `E2E-373 failing ${stamp}`,
    template: `E2E373Fail${stamp}`,
    // #378: unique per run, because the mailbox keeps every attempt row in the shared project.
    subject: `E2E failure code subject ${stamp}`,
  };
}

/** #378 §10 step 2: the mail id at the end of `errors.Send`. */
export function mailIdOf(send: string): string {
  return send.slice(send.lastIndexOf(" ") + 1);
}

/** The mailbox fields #378 §10 step 3 checks. */
export type MailboxMail = {
  itemId?: string;
  messageId?: string;
  mailId?: string | null;
  status?: string;
  failureCode?: string | null;
  isTestMail?: boolean | null;
  mailServerConfigurationId?: string | null;
  purpose?: string | null;
  body?: string | null;
  rawMime?: string | null;
};

/** #378 §10 steps 3-4: `GET GetMailBoxMail?<key>=<id>` with the console's session headers. */
export async function mailboxMail(
  page: Page,
  api: MailApi,
  key: "MessageId" | "ItemId",
  id: string,
): Promise<{ status: number; mail?: MailboxMail }> {
  const result = await callMailApi(
    page,
    api,
    "GET",
    `GetMailBoxMail?${key}=${encodeURIComponent(id)}`,
  );
  return { status: result.status, mail: (result.json as { mail?: MailboxMail }).mail };
}

/**
 * #378 §10 step 5: Outgoing Mails filtered by Status → Failed and searched by `subject`; returns
 * the row of that mail.
 */
export async function failedOutgoingRow(page: Page, subject: string): Promise<Locator> {
  await openEmailManagement(page);
  const outgoingTab = page.getByRole("tab", { name: "Outgoing Mails", exact: true });
  await expect(outgoingTab).toBeVisible({ timeout: 15_000 });
  await outgoingTab.click();
  const tabpanel = page.getByRole("tabpanel", { name: "Outgoing Mails", exact: true });
  await expect(tabpanel.getByRole("table")).toBeVisible({ timeout: 30_000 });

  await tabpanel.getByRole("button", { name: "Status", exact: true }).click();
  await page.getByRole("radio", { name: "Failed", exact: true }).click();
  await page.keyboard.press("Escape");
  await expect(page).toHaveURL(/[?&]status=Failed/, { timeout: 15_000 });

  await tabpanel.getByPlaceholder("Search...").first().fill(subject);
  const row = tabpanel.getByRole("link", { name: `Open ${subject}`, exact: true });
  await expect(row).toHaveCount(1, { timeout: 30_000 });
  return row;
}

/** #378 §4: the open page at 1440×900 and 390×844 (light theme), attached to the run. */
export async function attachScreenshots(page: Page, testInfo: TestInfo, state: string) {
  const original = page.viewportSize();
  for (const [size, viewport] of [
    ["1440x900", { width: 1440, height: 900 }],
    ["390x844", { width: 390, height: 844 }],
  ] as const) {
    await page.setViewportSize(viewport);
    const path = testInfo.outputPath(`${state}-${size}.png`);
    await page.screenshot({ path, fullPage: true });
    await testInfo.attach(`${state}-${size}`, { path, contentType: "image/png" });
  }
  if (original) await page.setViewportSize(original);
}

type ConfigRow = { itemId: string; name?: string; configurationName?: string };

/** §10 step 1: the id of the configuration named `name`, from `GET Gets`. */
export async function configurationIdNamed(page: Page, api: MailApi, name: string) {
  const result = await callMailApi(page, api, "GET", "Gets?pageNumber=1&pageSize=100");
  const json = result.json as unknown;
  const data = (json as { data?: unknown } | null)?.data;
  let list: ConfigRow[] = [];
  if (Array.isArray(json)) list = json as ConfigRow[];
  else if (Array.isArray(data)) list = data as ConfigRow[];
  return list.find((c) => (c.name ?? c.configurationName) === name)?.itemId;
}

/**
 * §10 step 2: a template on the configuration, in the language of the project's first template
 * (the test never names it). Returns the new template's id.
 */
export async function createTemplateOnConfiguration(
  page: Page,
  api: MailApi,
  name: string,
  mailConfigurationId: string,
  subject = "E2E failure code subject",
): Promise<string> {
  const sample = await callMailApi(
    page,
    api,
    "GET",
    "GetTemplates?pageNumber=1&pageSize=1&searchKey=&sortProperty=Name&isDescending=false&language=&mailConfigurationId=",
  );
  const language = sample.json.templates?.[0]?.language ?? "en-US";
  const result = await callMailApi(page, api, "POST", "SaveTemplate", {
    itemId: "",
    name,
    language,
    organizationId: "default",
    mailConfigurationId,
    templateSubject: subject,
    templateBody: "<p>E2E failure code body.</p>",
  });
  expect(result.status, JSON.stringify(result.json?.errors ?? null)).toBe(200);
  const itemId = result.json.itemId;
  expect(itemId, "SaveTemplate returned the new template's id").toBeTruthy();
  return itemId as string;
}

/** §10 step 3: Send test Email, then Send, and the SendToAny response it causes. */
export async function sendTestMailFromDetails(page: Page): Promise<SendFailure> {
  await page.getByRole("button", { name: "Send test Email", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Send test email" });
  await expect(dialog).toBeVisible();
  const responded = page.waitForResponse(
    (r: Response) => r.request().method() === "POST" && SEND_TO_ANY_URL.test(r.url()),
    { timeout: 60_000 },
  );
  await dialog.getByRole("button", { name: "Send", exact: true }).click();
  const response = await responded;
  const raw = await response.text();
  let errors: SendFailure["errors"] = {};
  try {
    errors = ((JSON.parse(raw) as { errors?: SendFailure["errors"] }).errors ??
      {}) as SendFailure["errors"];
  } catch {
    // Left empty: the status and body assertions report what came back.
  }
  return { status: response.status(), errors, raw };
}

/**
 * The open toast that shows `text`. The toaster renders each toast as an `<li data-state="open">`;
 * its `role="status"` sits on a separate announcement element, not on the `<li>`.
 */
export const toastShowing = (page: Page, text: string): Locator =>
  page.locator('li[data-state="open"]').filter({ hasText: text });

/** How many times `needle` occurs in `haystack`. */
export const occurrences = (haystack: string, needle: string): number =>
  needle.length === 0 ? 0 : haystack.split(needle).length - 1;

/**
 * #379 (story #373 Phase 3) §10 step 2: the Mail API with its base moved from `/api/os/Mail` to
 * another path on the same host (the logic area, or the bare os-host path), same session.
 */
export const withBase = (api: MailApi, base: string): MailApi => ({
  ...api,
  base: api.base.replace(/\/api\/os\/Mail$/i, base),
});

/** One list call as §10 step 2 checks it: the status, the field errors and the template names. */
export type ListCall = { status: number; errors: Record<string, string>; names: string[] };

/** #379 §10 step 2: `GET <pathAndQuery>` on `api` with the console's session headers. */
export async function listCall(page: Page, api: MailApi, pathAndQuery: string): Promise<ListCall> {
  const result = await callMailApi(page, api, "GET", pathAndQuery);
  return {
    status: result.status,
    errors: result.json.errors ?? {},
    names: (result.json.templates ?? []).map((t) => t.name ?? ""),
  };
}

const GET_TEMPLATES_URL = /\/api\/(?:os\/)?Mail\/GetTemplates\/?(\?.*)?$/i;

/** The `pageNumber` a console GetTemplates request sends. */
const pageNumberOf = (request: Request): string | null =>
  new URL(request.url()).searchParams.get("pageNumber");

/** The next GetTemplates request the console sends, or the next one for page `pageNumber`. */
const nextTemplatesRequest = (page: Page, pageNumber?: string): Promise<Request> =>
  page.waitForRequest(
    (r: Request) =>
      GET_TEMPLATES_URL.test(r.url()) &&
      (pageNumber === undefined || pageNumberOf(r) === pageNumber),
    { timeout: 60_000 },
  );

/**
 * #379 §10 step 3: Email Templates asks for page 1 first (H6). When there is more than one page,
 * page 2 asks for 2 and shows the rows after the first page, and going back asks for 1 again (H7).
 * Then a search for `templateName` shows the run's template on the first page.
 */
export async function templateListPagesFromOne(page: Page, templateName: string) {
  const first = nextTemplatesRequest(page);
  await openEmailManagement(page);
  expect(pageNumberOf(await first), "the list's first request").toBe("1");

  const tabpanel = page.getByRole("tabpanel", { name: "Templates", exact: true });
  const table = tabpanel.getByRole("table");
  await expect(table).toBeVisible({ timeout: 30_000 });
  const range = tabpanel.getByText(/^\d+–\d+ of \d+$/);
  await expect(range).toHaveText(/^1–\d+ of \d+$/, { timeout: 15_000 });

  const next = tabpanel.getByRole("button", { name: "Go to next page", exact: true });
  const morePages = await next.isEnabled();
  // Say in the report whether H7 (page 2 and back) ran: it needs more than one page of templates.
  test.info().annotations.push({
    type: "#379 H7",
    description: morePages ? "paged to 2 and back" : "one page of templates only: not paged",
  });
  if (morePages) {
    const second = nextTemplatesRequest(page, "2");
    await next.click();
    await second;
    await expect(range).not.toHaveText(/^1–/, { timeout: 15_000 });

    const back = nextTemplatesRequest(page, "1");
    await tabpanel.getByRole("button", { name: "Go to previous page", exact: true }).click();
    await back;
    await expect(range).toHaveText(/^1–\d+ of \d+$/, { timeout: 15_000 });
  }

  await tabpanel.getByPlaceholder("Search...").first().fill(templateName);
  await expect(table.getByRole("cell", { name: templateName, exact: true })).toBeVisible({
    timeout: 30_000,
  });
}
