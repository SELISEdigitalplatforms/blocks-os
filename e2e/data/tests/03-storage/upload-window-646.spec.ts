import { expect, type Locator, type Page, type Response, type Route } from "@playwright/test";
import { test } from "../../support/test-base";
import { clickDataAreaLink, openEnvironment } from "../../support/navigation";
import { dismissSessionConflictIfPresent } from "../../support/session-conflict";

/**
 * os#660 (story #646, spec §10 T6 and T7) — a failed upload shows a readable reason (#646), and
 * a long file name stays inside the upload window (#647).
 *
 * Runs on dev after the merge with the suite's account. The storage list and the folder listing
 * are made up as in storage-advanced.spec.ts, once as an SFTP storage and once as an Azure one.
 * Every upload request is answered in the browser with a made-up refusal or success, so nothing is
 * stored: the test fails if an upload request is answered by anyone else. T7 chooses files and
 * never uploads.
 */

const ACTION_TIMEOUT = 30_000;
const CONFIGURATION_NAME = "E2E Upload 646";
const CONFIGURATION_ID = "e2e-mocked-upload-646";
const TRANSFER_PATH = "/e2e-646-transfer";
const STUB_HEADER = "x-e2e-answered-by";

const UPLOAD_PATHS = [
  "/get-pre-signed-url-for-upload",
  "/complete-upload",
  "/upload-file-to-local-storage",
  TRANSFER_PATH,
];

const TEXT = {
  reason: "Forbidden: E2E_Made_Up_Reason",
  access: "You don't have access to do this in this environment. Ask the project owner.",
  general: "The upload failed and the server gave no reason. Try again later.",
  connection: "The connection to the server was lost. Check your connection and try again.",
  uploadedOne: "1 file(s) uploaded successfully!",
} as const;

/** What a made-up answer does: a status with a body, or a broken connection. */
type Answer = { status: number; json?: unknown } | "broken";

const FAILURES: Record<string, Answer> = {
  "403 with a reason": {
    status: 403,
    json: { IsSuccess: false, Errors: { Message: TEXT.reason } },
  },
  "403 Feature_Access_Denied": {
    status: 403,
    json: {
      IsSuccess: false,
      Errors: { Message: "Forbidden: Feature_Access_Denied", RequiredAccess: "storage::edit" },
    },
  },
  "403 without a body": { status: 403 },
  "500 problem answer": {
    status: 500,
    json: {
      type: "https://tools.ietf.org/html/rfc9110#section-15.6.1",
      title: "An error occurred while processing your request.",
      status: 500,
      detail: "An unexpected error occurred.",
      instance: "/api/data/files/upload",
    },
  },
  "broken connection": "broken",
};

/** The five failures of T6, in an order where two neighbours never expect the same text. */
const SERVER_CASES: Array<[keyof typeof FAILURES, string]> = [
  ["403 with a reason", TEXT.reason],
  ["403 without a body", TEXT.access],
  ["500 problem answer", TEXT.general],
  ["403 Feature_Access_Denied", TEXT.access],
  ["broken connection", TEXT.connection],
];

async function answer(route: Route, reply: Answer) {
  if (reply === "broken") {
    await route.abort("failed").catch(() => undefined);
    return;
  }
  const headers = { [STUB_HEADER]: "e2e" };
  await route
    .fulfill(
      reply.json === undefined
        ? { status: reply.status, headers, body: "" }
        : { status: reply.status, headers, json: reply.json },
    )
    .catch(() => undefined);
}

/** The made-up answers the upload requests get; a test changes them between its steps. */
type UploadAnswers = {
  sftp: (fileName: string) => Answer;
  presign: Answer;
  transfer: Answer;
  completion: Answer;
};

const uploaded = (status = 200): Answer => ({
  status,
  json: { isSuccess: true, fileId: "e2e-646-file", fileVersion: 1, errors: null },
});

async function mockUploads(page: Page, answers: UploadAnswers) {
  const origin = new URL(page.url()).origin;
  await page.route("**/upload-file-to-local-storage**", async (route) => {
    const body = route.request().postDataBuffer()?.toString("latin1") ?? "";
    const fileName = /filename="([^"]+)"/.exec(body)?.[1] ?? "";
    await answer(route, answers.sftp(fileName));
  });
  await page.route("**/get-pre-signed-url-for-upload**", async (route) => {
    await answer(route, answers.presign);
  });
  await page.route(`**${TRANSFER_PATH}**`, async (route) => {
    await answer(route, answers.transfer);
  });
  await page.route("**/complete-upload**", async (route) => {
    await answer(route, answers.completion);
  });
  return origin;
}

const presigned = (origin: string, completion: boolean): Answer => ({
  status: 200,
  json: {
    isSuccess: true,
    uploadUrl: `${origin}${TRANSFER_PATH}`,
    fileId: "e2e-646-file",
    fileVersionId: "e2e-646-version",
    uploadCompletionRequired: completion,
    requiredHeaders: {},
    errors: null,
  },
});

async function mockStorage(page: Page, storageStrategy: "SftpStorage" | "Azure") {
  const now = new Date().toISOString();
  await page.route("**/Storage/Gets**", async (route) => {
    await route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify([
        {
          itemId: CONFIGURATION_ID,
          name: CONFIGURATION_NAME,
          storageStrategy,
          accessKey: null,
          secretKey: null,
          cloudStorageRegionEndPoint: null,
          connectionString: null,
          createdBy: "e2e",
          createdDate: now,
          lastUpdatedBy: "e2e",
          lastUpdatedDate: now,
          organizationIds: [],
          tags: [],
          host: null,
          port: null,
          userName: null,
          password: null,
          remoteBasePath: null,
        },
      ]),
    });
  });
  await page.route("**/get-objects**", async (route) => {
    await route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify({ items: [], totalChildCount: 0, hasMore: false }),
    });
  });
}

/** Opens the made-up storage and its upload window. The window is at the storage's root. */
async function openUploadWindow(page: Page, storageStrategy: "SftpStorage" | "Azure") {
  await mockStorage(page, storageStrategy);
  await openEnvironment(page);
  await dismissSessionConflictIfPresent(page);
  await clickDataAreaLink(page, "Storage");
  const card = page
    .getByRole("main")
    .getByRole("heading", { name: CONFIGURATION_NAME, exact: true })
    .first();
  await expect(card).toBeVisible({ timeout: ACTION_TIMEOUT });
  await card.click();
  await expect(page).toHaveURL(/storage\?id=/, { timeout: ACTION_TIMEOUT });
  const addNew = page.getByRole("button", { name: "Add New" }).first();
  await expect(addNew).toBeVisible({ timeout: ACTION_TIMEOUT });
  await addNew.click();
  await page.getByRole("menuitem", { name: "Upload file" }).click();
  const dialog = uploadWindow(page);
  await expect(dialog).toBeVisible({ timeout: ACTION_TIMEOUT });
  return dialog;
}

const uploadWindow = (page: Page): Locator =>
  page.getByRole("dialog").filter({ has: page.getByRole("heading", { name: "Upload File" }) });

async function chooseFiles(dialog: Locator, names: string[]) {
  await dialog
    .locator('input[type="file"]')
    .setInputFiles(
      names.map((name) => ({ name, mimeType: "text/plain", buffer: Buffer.from("e2e") })),
    );
  for (const name of names) {
    await expect(dialog.getByText(name, { exact: true })).toBeVisible({ timeout: ACTION_TIMEOUT });
  }
}

/** The description of the newest toast; the console shows one toast at a time. */
const toastWith = (page: Page, text: string) => page.getByText(text, { exact: true }).first();

/** Fails when an upload request was answered by the server instead of the test. */
function watchUploadAnswers(page: Page) {
  const leaked: string[] = [];
  const onResponse = (response: Response) => {
    const path = new URL(response.url()).pathname;
    if (!UPLOAD_PATHS.some((part) => path.endsWith(part))) return;
    if (response.headers()[STUB_HEADER] !== "e2e") leaked.push(path);
  };
  page.on("response", onResponse);
  return { leaked, stop: () => page.off("response", onResponse) };
}

/** Records every text the toast area shows, so a toast replaced at once is seen too. */
async function recordToasts(page: Page) {
  await page.evaluate(() => {
    const seen: string[] = [];
    const observer = new MutationObserver(() => {
      for (const node of Array.from(document.querySelectorAll('[role="region"] li'))) {
        const text = node.textContent ?? "";
        if (text && !seen.includes(text)) seen.push(text);
      }
    });
    observer.observe(document.body, { childList: true, subtree: true, characterData: true });
    (window as unknown as Record<string, unknown>).__e2eToasts = { seen, observer };
  });
  return () =>
    page.evaluate(() => {
      const state = (window as unknown as Record<string, unknown>).__e2eToasts as {
        seen: string[];
        observer: MutationObserver;
      };
      state.observer.disconnect();
      return state.seen;
    });
}

async function expectUploadMessage(page: Page, dialog: Locator, text: string) {
  await dialog.getByRole("button", { name: "Upload", exact: true }).click();
  const toast = toastWith(page, `doc.txt: ${text}`);
  await expect(toast).toBeVisible({ timeout: ACTION_TIMEOUT });
  const shown = (await toast.innerText()).trim();
  expect(shown).not.toContain("[object Object]");
  expect(shown).not.toContain("https://");
  expect(shown).not.toContain("Failed to fetch");
  // A failed upload keeps the window open with the file.
  await expect(dialog.getByText("doc.txt", { exact: true })).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Upload", exact: true })).toBeEnabled({
    timeout: ACTION_TIMEOUT,
  });
}

test.describe("feature: upload window (#646, #647)", () => {
  test.use({ actionTimeout: ACTION_TIMEOUT });

  test("T6: a failed upload tells why (H1, H3, H4, C1 to C4)", async ({ page }) => {
    test.setTimeout(420_000);
    const watch = watchUploadAnswers(page);
    const answers: UploadAnswers = {
      sftp: () => uploaded(),
      presign: uploaded(),
      transfer: { status: 201 },
      completion: uploaded(),
    };
    try {
      await test.step("SFTP: the five failures", async () => {
        const dialog = await openUploadWindow(page, "SftpStorage");
        await mockUploads(page, answers);
        await chooseFiles(dialog, ["doc.txt"]);
        for (const [failure, text] of SERVER_CASES) {
          answers.sftp = () => FAILURES[failure];
          await test.step(failure, () => expectUploadMessage(page, dialog, text));
        }
      });

      await test.step("Azure: the upload link, the transfer and the completion", async () => {
        await page.unrouteAll({ behavior: "ignoreErrors" });
        const dialog = await openUploadWindow(page, "Azure");
        const origin = await mockUploads(page, answers);
        await chooseFiles(dialog, ["doc.txt"]);
        for (const [failure, text] of SERVER_CASES) {
          answers.presign = FAILURES[failure];
          await test.step(`upload link: ${failure}`, () => expectUploadMessage(page, dialog, text));
        }

        answers.presign = presigned(origin, false);
        answers.transfer = FAILURES["403 with a reason"];
        await test.step("transfer: 403 from the provider (C4)", () =>
          expectUploadMessage(page, dialog, TEXT.general));
        answers.transfer = "broken";
        await test.step("transfer: broken connection (C3)", () =>
          expectUploadMessage(page, dialog, TEXT.connection));

        answers.presign = presigned(origin, true);
        answers.transfer = { status: 201 };
        answers.completion = FAILURES["403 without a body"];
        await test.step("completion: 403 without a body", () =>
          expectUploadMessage(page, dialog, TEXT.access));
        answers.completion = FAILURES["500 problem answer"];
        await test.step("completion: 500 problem answer", () =>
          expectUploadMessage(page, dialog, TEXT.general));
      });

      await test.step("two files, one fails: its name and reason, and the other is counted (H4)", async () => {
        await page.unrouteAll({ behavior: "ignoreErrors" });
        const dialog = await openUploadWindow(page, "SftpStorage");
        await mockUploads(page, answers);
        answers.sftp = (fileName) =>
          fileName === "bad.txt" ? FAILURES["403 without a body"] : uploaded();
        await chooseFiles(dialog, ["good.txt", "bad.txt"]);
        const stopToasts = await recordToasts(page);
        await dialog.getByRole("button", { name: "Upload", exact: true }).click();
        await expect(toastWith(page, `bad.txt: ${TEXT.access}`)).toBeVisible({
          timeout: ACTION_TIMEOUT,
        });
        // One file was uploaded, so the window closes.
        await expect(dialog).toBeHidden({ timeout: ACTION_TIMEOUT });
        const toasts = await stopToasts();
        expect(
          toasts.some((text) => text.includes(TEXT.uploadedOne)),
          `the success message counts one file: ${toasts.join(" | ")}`,
        ).toBe(true);
        expect(toasts.some((text) => text.includes("good.txt"))).toBe(false);
      });

      expect(watch.leaked, "every upload request was answered by the test").toEqual([]);
    } finally {
      watch.stop();
      await page.unrouteAll({ behavior: "ignoreErrors" });
    }
  });

  test("T7: long file names stay inside the window at 360 and 1280 px (H5 to H7)", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    const watch = watchUploadAnswers(page);
    try {
      const dialog = await openUploadWindow(page, "SftpStorage");
      for (const viewport of [
        { width: 360, height: 800 },
        { width: 1280, height: 800 },
      ]) {
        await page.setViewportSize(viewport);
        for (const letters of [40, 60, 80, 120]) {
          await test.step(`${letters} letters at ${viewport.width} px`, async () => {
            const name = `${"n".repeat(letters - 4)}.txt`;
            await chooseFiles(dialog, [name]);
            const label = dialog.getByText(name, { exact: true });
            await expect(label).toHaveAttribute("title", name);

            // No sideways scroll, in the window or on the page.
            const overflow = await dialog.evaluate((box) => ({
              dialog: box.scrollWidth - box.clientWidth,
              page: document.documentElement.scrollWidth - document.documentElement.clientWidth,
            }));
            expect(overflow.dialog, "the window scrolls sideways").toBeLessThanOrEqual(0);
            expect(overflow.page, "the page scrolls sideways").toBeLessThanOrEqual(0);

            // The three buttons lie inside the window and the screen, and can be clicked.
            const frame = (await dialog.boundingBox())!;
            const remove = dialog.getByRole("button", { name: `Remove ${name}` });
            for (const button of [
              dialog.getByRole("button", { name: "Upload", exact: true }),
              dialog.getByRole("button", { name: "Cancel", exact: true }),
              remove,
            ]) {
              const box = (await button.boundingBox())!;
              expect(box.x).toBeGreaterThanOrEqual(frame.x - 0.5);
              expect(box.x + box.width).toBeLessThanOrEqual(frame.x + frame.width + 0.5);
              expect(box.x + box.width).toBeLessThanOrEqual(viewport.width + 0.5);
              await button.click({ trial: true });
            }

            // A name that does not fit ends with "…" (H6).
            const cut = await label.evaluate((node) => ({
              clipped: node.scrollWidth > node.clientWidth,
              ellipsis: getComputedStyle(node).textOverflow === "ellipsis",
            }));
            expect(cut.ellipsis).toBe(true);
            if (letters === 120) expect(cut.clipped, "a 120-letter name is shortened").toBe(true);

            await remove.click();
            await expect(label).toBeHidden();
          });
        }
      }
      expect(watch.leaked).toEqual([]);
    } finally {
      watch.stop();
      await page.unrouteAll({ behavior: "ignoreErrors" });
      await page.setViewportSize({ width: 1440, height: 900 });
    }
  });
});
