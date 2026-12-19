import {
  expect,
  type APIResponse,
  type Locator,
  type Page,
  type Request,
  type Response,
  type TestInfo,
} from "@playwright/test";

/**
 * Workflow export and import through the console (blocks-os-net-react#284, story #258 S3): the import dialog
 * (Choose file → Review → Import) and the S2 jobs behind it. Imported workflows are found in the workflow list with
 * the console's own credentials, taken from the request the page sent (as console-api.ts does). No token is read or
 * printed.
 */

export type TransferApi = {
  origin: string;
  /** The project's tenant key (x-blocks-key), also the tenant id in webhook URLs. */
  tenantKey: string;
  get: (path: string) => Promise<APIResponse>;
  post: (path: string, data: unknown) => Promise<APIResponse>;
};

const JOB_TIMEOUT = 5 * 60_000;

/** A POST response to a path, e.g. `isPost(/\/Workflow\/ImportApply$/)`. */
export const isPost = (path: RegExp) => (response: Response) =>
  response.request().method() === "POST" && path.test(new URL(response.url()).pathname);

/** The console's credentials, from a request it sent. */
export async function transferApiFrom(page: Page, request: Request): Promise<TransferApi> {
  const origin = new URL(request.url()).origin;
  const sent = await request.allHeaders();
  const headers: Record<string, string> = Object.fromEntries(
    Object.entries(sent).filter(([name]) =>
      ["cookie", "authorization", "x-blocks-key"].includes(name.toLowerCase()),
    ),
  );
  headers.origin = origin;
  headers.referer = `${origin}/`;
  const tenantKey =
    Object.entries(headers).find(([name]) => name.toLowerCase() === "x-blocks-key")?.[1] ?? "";
  expect(tenantKey, "the console sends a tenant key").not.toBe("");
  return {
    origin,
    tenantKey,
    get: (path) => page.request.get(`${origin}${path}`, { headers }),
    post: (path, data) => page.request.post(`${origin}${path}`, { headers, data }),
  };
}

export const importDialog = (page: Page): Locator =>
  page.getByRole("dialog", { name: "Import workflows" });

/** On the Workflows page: Import → the dialog on Choose file. */
export async function openImportDialog(page: Page): Promise<Locator> {
  await page.getByRole("button", { name: "Import", exact: true }).first().click();
  const dialog = importDialog(page);
  await expect(dialog).toBeVisible({ timeout: 15_000 });
  await expect(dialog.getByTestId("import-drop-zone")).toBeVisible();
  return dialog;
}

/** Sets the dialog's file input (hidden behind the drop zone). */
export async function chooseImportFile(
  dialog: Locator,
  name: string,
  content: unknown,
): Promise<void> {
  const text = typeof content === "string" ? content : JSON.stringify(content, null, 2);
  await dialog.getByLabel("Workflow file").setInputFiles({
    name,
    mimeType: "application/json",
    buffer: Buffer.from(text, "utf8"),
  });
}

/** The Review step: the server read and previewed the file. */
export async function expectReview(dialog: Locator): Promise<void> {
  await expect(dialog.getByTestId("workflow-import-review")).toBeVisible({ timeout: 60_000 });
}

/**
 * The dialog's confirm button. Drift d9d7524d ("Data transfer: update existing items on import, new review screens",
 * PR #359): it reads "Import N workflow(s)" once the review has items to write, and plain "Import" otherwise.
 */
export const importConfirmButton = (dialog: Locator): Locator =>
  dialog.getByRole("button", { name: /^Import( \d+ workflows?)?$/ });

/** Clicks Import, waits for the queued answer, and expects the dialog to close. */
export async function applyImport(
  page: Page,
  dialog: Locator,
): Promise<{ importId: string; api: TransferApi }> {
  const answer = page.waitForResponse(isPost(/\/Workflow\/ImportApply$/), { timeout: 60_000 });
  await importConfirmButton(dialog).click();
  const response = await answer;
  expect(response.status(), "Workflow/ImportApply").toBe(200);
  const body = (await response.json()) as { importId: string; status: string };
  expect(body.status).toBe("Queued");
  await expect(dialog).toBeHidden({ timeout: 15_000 });
  return { importId: body.importId, api: await transferApiFrom(page, response.request()) };
}

/** Workflows named exactly `name` (GetAll's search is a regex, so the name is escaped). */
export async function workflowsNamed(
  api: Pick<TransferApi, "post">,
  name: string,
): Promise<{ itemId: string; name: string }[]> {
  const response = await api.post("/api/logic/Workflow/GetAll", {
    search: name.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"),
    pageNumber: 0,
    pageSize: 50,
  });
  expect(response.ok(), `GetAll answered HTTP ${response.status()}`).toBeTruthy();
  const body = (await response.json()) as { data?: { itemId: string; name: string }[] };
  return (body.data ?? []).filter((workflow) => workflow.name === name);
}

/**
 * Polls the workflow list (`Workflow/GetAll`) until the import job created a workflow named `name` whose id is not
 * in `knownIds` (up to 5 minutes), and returns its id.
 */
export async function waitForImportedWorkflow(
  api: TransferApi,
  name: string,
  knownIds: string[] = [],
): Promise<string> {
  let workflowId = "";
  await expect
    .poll(
      async () => {
        const found = await workflowsNamed(api, name);
        workflowId = found.find((workflow) => !knownIds.includes(workflow.itemId))?.itemId ?? "";
        return workflowId;
      },
      { timeout: JOB_TIMEOUT, intervals: [3_000, 5_000], message: `the imported workflow ${name}` },
    )
    .not.toBe("");
  return workflowId;
}

/**
 * The "export finished" / "import finished" toasts need S2's notification seeds on dev (§10 P2). When the toast
 * does not come, the wait is recorded as blocked by P2, not as a failure.
 */
export async function expectFinishedToastOrBlocked(
  page: Page,
  text: string,
  testInfo: TestInfo,
  timeout = 90_000,
): Promise<boolean> {
  const seen = await page
    .getByText(text, { exact: true })
    .first()
    .waitFor({ state: "visible", timeout })
    .then(
      () => true,
      () => false,
    );
  if (!seen) {
    testInfo.annotations.push({
      type: "blocked",
      description: `"${text}" toast not shown: blocked by P2 (S2 seed-root.js steps on dev)`,
    });
  }
  return seen;
}

/**
 * Start recording whether a toast with `text` is shown, from now on, however briefly. The console keeps one toast
 * at a time (client use-toast TOAST_LIMIT 1), and a fast import job's "Your import finished" toast replaces
 * "Import started" within about half a second (diag-sched-import-r1 2026-12-11), too fast for a polling
 * toBeVisible. Resolve the returned check with expect.poll.
 */
export async function recordToast(page: Page, text: string): Promise<() => Promise<boolean>> {
  const flag = `__e2eToastSeen_${text.replace(/\W+/g, "_")}`;
  await page.evaluate(
    ({ flag, text }) => {
      const w = window as unknown as Record<string, boolean>;
      w[flag] = false;
      const seen = () =>
        Array.from(document.querySelectorAll("ol li")).some((toast) =>
          (toast.textContent ?? "").includes(text),
        );
      const observer = new MutationObserver(() => {
        if (seen()) {
          w[flag] = true;
          observer.disconnect();
        }
      });
      observer.observe(document.body, { childList: true, subtree: true, characterData: true });
    },
    { flag, text },
  );
  return () =>
    page.evaluate((flag) => (window as unknown as Record<string, boolean>)[flag] === true, flag);
}
